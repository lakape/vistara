using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace Vistara.Core.Sync
{
    static class Clock
    {
        public static long Milliseconds => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
    }

    static class Sockets
    {
        const int ConnectMilliseconds = 5000;
        /// For the first messages, before the threads of a Connection watch the time.
        const int HandshakeMilliseconds = 10_000;

        public static TcpClient Connect(string host, int port)
        {
            var client = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                if (!client.ConnectAsync(host, port).Wait(ConnectMilliseconds))
                    throw new IOException("No answer.");
                Prepare(client);
                return client;
            }
            catch (AggregateException)
            {
                client.Dispose();
                // Without the cause: its text has the address, and an app may log this.
                throw new IOException("No connection.");
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        public static void Prepare(TcpClient client)
        {
            // An edit must not wait for more data to fill a packet.
            client.NoDelay = true;
            client.ReceiveTimeout = HandshakeMilliseconds;
            client.SendTimeout = HandshakeMilliseconds;
        }
    }

    /// Messages over an encrypted connection. One thread reads, one writes and one works on files, so a slow disk or a slow
    /// network never blocks whoever sends. Files only go out when nothing else waits.
    sealed class Connection : IDisposable
    {
        /// Per frame, before the content.
        const byte Last = 0;
        const byte More = 1;

        /// What a device may send at once. The Studio sends whole projects.
        public const int MostFromDevice = 4 << 20;
        public const int MostFromStudio = 64 << 20;
        const int MostQueued = 96 << 20;
        /// More pieces than a well-behaved device has asked for. Then the thread for files waits.
        const int MostPieces = 2 * Transfer.MostAsked;
        const int MostFileWork = 100;

        const int PingMilliseconds = 3000;
        const int SilenceMilliseconds = 10_000;
        const int AnswerMilliseconds = 30_000;
        /// An edit costs a check of the whole project, so it counts more than a position.
        const int MessagesPerSecond = 1000;
        const int CostOfEdit = 5;

        sealed class Entry
        {
            public byte[] Content = Array.Empty<byte>();
            public string? Part;
        }

        readonly Frames frames;
        readonly int most;
        readonly object gate = new object();
        readonly Queue<Entry> urgent = new Queue<Entry>();
        readonly Dictionary<string, Entry> positions = new Dictionary<string, Entry>();
        readonly Queue<byte[]> pieces = new Queue<byte[]>();
        readonly BlockingCollection<Action> fileWork = new BlockingCollection<Action>(MostFileWork);
        long queued;
        volatile bool closed;
        bool ending;
        long received = Clock.Milliseconds;
        long sent = Clock.Milliseconds;
        long writingSince = long.MaxValue;
        double budget = MessagesPerSecond;

        public Connection(Frames frames, int most) => (this.frames, this.most) = (frames, most);

        /// Set before Run. Messages about files go there and not to Receive.
        public Transfer? Files { get; set; }

        /// Reads until the connection ends, which it always does with an exception. Receive runs on this thread.
        public void Run(Action<object> receive)
        {
            var writer = Start("writer", Write);
            var worker = Start("files", WorkOnFiles);
            try
            {
                var refilled = Clock.Milliseconds;
                while (true)
                {
                    var message = Wire.Decode(ReadMessage());
                    switch (message)
                    {
                        case Ping _:
                            break;
                        case Get _:
                        case Data _:
                        case Missing _:
                        case ScanOffer _:
                            OnFiles(() => Files?.Receive(message));
                            break;
                        default:
                            receive(message);
                            break;
                    }
                    if (message is Data)
                        continue;
                    // Too many messages only slow down the one who sends them.
                    var now = Clock.Milliseconds;
                    budget = Math.Min(MessagesPerSecond, budget + (now - refilled) * MessagesPerSecond / 1000.0);
                    refilled = now;
                    budget -= message is Edit ? CostOfEdit : 1;
                    if (budget < 0)
                        Thread.Sleep((int)Math.Ceiling(-budget * 1000 / MessagesPerSecond));
                }
            }
            finally
            {
                Dispose();
                writer.Join();
                worker.Join();
            }
        }

        /// Never blocks.
        public void Send(object message)
        {
            var content = Wire.Encode(message);
            lock (gate)
            {
                if (closed || ending)
                    return;
                if (message is Drag drag)
                {
                    // Only the newest position counts. It takes the place of the one that still waits.
                    if (positions.TryGetValue(drag.Part, out var waiting))
                    {
                        queued += content.Length - waiting.Content.Length;
                        waiting.Content = content;
                        return;
                    }
                    urgent.Enqueue(positions[drag.Part] = new Entry { Content = content, Part = drag.Part });
                }
                else
                {
                    // Whatever comes after this message must not overtake it.
                    positions.Clear();
                    urgent.Enqueue(new Entry { Content = content });
                }
                queued += content.Length;
                Monitor.PulseAll(gate);
                if (queued <= MostQueued)
                    return;
            }
            // The other side does not read.
            Dispose();
        }

        /// For the thread that works on files. Waits while too many pieces are on their way.
        public void SendFile(object message)
        {
            // Missing is an answer too, and answers stay in the order of the requests.
            if (!(message is Data || message is Missing))
            {
                Send(message);
                return;
            }
            var content = Wire.Encode(message);
            lock (gate)
            {
                while (pieces.Count >= MostPieces && !closed)
                    Monitor.Wait(gate);
                pieces.Enqueue(content);
                Monitor.PulseAll(gate);
            }
        }

        /// Runs on the thread for files. Waits if there is too much to do.
        public void OnFiles(Action work)
        {
            try
            {
                fileWork.Add(work);
            }
            catch (Exception e) when (e is InvalidOperationException || e is ObjectDisposedException)
            {
            }
        }

        /// Call it several times a second.
        public void Tick(Func<IEnumerable<string>> missingAssets)
        {
            var now = Clock.Milliseconds;
            if (now - Interlocked.Read(ref received) > SilenceMilliseconds || now - Interlocked.Read(ref writingSince) > SilenceMilliseconds)
            {
                Dispose();
                return;
            }
            if (now - Interlocked.Read(ref sent) > PingMilliseconds)
                Send(new Ping());
            if (fileWork.Count == 0)
                OnFiles(() =>
                {
                    if (Files == null)
                        return;
                    if (Clock.Milliseconds - Files.WaitingSince > AnswerMilliseconds)
                        throw new ProtocolException("No answer to a request for a file.");
                    Files.Tick(missingAssets());
                });
        }

        /// Sends what waits, then closes.
        public void End()
        {
            lock (gate)
            {
                ending = true;
                Monitor.PulseAll(gate);
            }
        }

        byte[] ReadMessage()
        {
            using var message = new MemoryStream();
            while (true)
            {
                var frame = frames.ReadShared();
                Interlocked.Exchange(ref received, Clock.Milliseconds);
                if (frame.Array![0] > More)
                    throw new ProtocolException("An unknown frame.");
                if (frame.Array[0] == Last && message.Length == 0)
                    return frame.Slice(1).ToArray();
                message.Write(frame.Array, 1, frame.Count - 1);
                if (message.Length > most)
                    throw new ProtocolException("A message is too long.");
                if (frame.Array[0] == Last)
                    return message.ToArray();
                if (frame.Count == 1)
                    throw new ProtocolException("An empty frame.");
            }
        }

        void Write()
        {
            var frame = new byte[Frames.MostPlain];
            while (true)
            {
                byte[] content;
                lock (gate)
                {
                    while (!closed && !ending && urgent.Count == 0 && pieces.Count == 0)
                        Monitor.Wait(gate);
                    if (closed)
                        return;
                    if (urgent.Count > 0)
                    {
                        var entry = urgent.Dequeue();
                        if (entry.Part != null && positions.TryGetValue(entry.Part, out var waiting) && waiting == entry)
                            positions.Remove(entry.Part);
                        content = entry.Content;
                        queued -= content.Length;
                    }
                    else if (ending)
                        return;
                    else
                    {
                        content = pieces.Dequeue();
                        Monitor.PulseAll(gate);
                    }
                }
                Interlocked.Exchange(ref writingSince, Clock.Milliseconds);
                for (var at = 0; at < content.Length;)
                {
                    var count = Math.Min(frame.Length - 1, content.Length - at);
                    frame[0] = at + count < content.Length ? More : Last;
                    Buffer.BlockCopy(content, at, frame, 1, count);
                    frames.Write(frame, 0, 1 + count);
                    at += count;
                    // Slow is fine as long as it goes on.
                    Interlocked.Exchange(ref writingSince, Clock.Milliseconds);
                }
                Interlocked.Exchange(ref writingSince, long.MaxValue);
                Interlocked.Exchange(ref sent, Clock.Milliseconds);
            }
        }

        void WorkOnFiles()
        {
            try
            {
                foreach (var work in fileWork.GetConsumingEnumerable())
                {
                    if (closed)
                        return;
                    work();
                }
            }
            finally
            {
                Files?.Dispose();
            }
        }

        Thread Start(string name, Action run)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    run();
                }
                // Whatever goes wrong with one device ends its connection and nothing else.
                catch (Exception)
                {
                }
                Dispose();
            })
            { IsBackground = true, Name = "Vistara " + name };
            thread.Start();
            return thread;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (closed)
                    return;
                closed = true;
                Monitor.PulseAll(gate);
            }
            fileWork.CompleteAdding();
            frames.Dispose();
        }
    }
}
