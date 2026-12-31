using System;
using System.Collections.Generic;
using System.Linq;

namespace Vistara.Core
{
    /// Large arrays that are used again. A new one each time would call the garbage collector, and that stops the picture.
    public static class Spare
    {
        const int Most = 4;
        static readonly List<byte[]> Free = new List<byte[]>();

        /// At least of this size, with anything in it.
        public static byte[] Take(int size)
        {
            // Files are nearly of the same size. A little more room, and the array of the last one fits.
            var step = 1 << 16;
            while (step < size / 8)
                step *= 2;
            size = (size + step - 1) / step * step;
            lock (Free)
            {
                var found = Free.Where(a => a.Length >= size).OrderBy(a => a.Length).FirstOrDefault();
                return found != null && Free.Remove(found) ? found : new byte[size];
            }
        }

        /// Nobody uses it any more.
        public static void Give(byte[] array)
        {
            lock (Free)
            {
                Free.Add(array);
                if (Free.Count > Most)
                    Free.Remove(Free.OrderBy(a => a.Length).First());
            }
        }

        public static void Clear()
        {
            lock (Free)
                Free.Clear();
        }
    }
}