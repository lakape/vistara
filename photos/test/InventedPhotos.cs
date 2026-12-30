using System.Numerics;
using System.Text;
using Vistara.Photos;

/// Photos of an invented empty room of 5 x 2.5 x 4 metres, and a COLMAP that answers with what it would find in them.
/// Its model is turned and in a scale of its own, as a real one is.
sealed class InventedPhotos
{
    public static readonly Vector3 Low = new(1, 0, 2), High = new(6, 2.5f, 6);
    const int Width = 640, Height = 480;
    const float Focal = 400;

    /// From the room into the model of COLMAP.
    public static readonly Similarity Model = new(0.37f, Quaternion.CreateFromYawPitchRoll(0.4f, 1.1f, -0.7f), new(3, -2, 5));

    public string Photos { get; }
    public string Colmap { get; }
    public (string Name, Quaternion Turn, Vector3 Position)[] Views { get; }

    /// Each photo names a place and a serial number.
    public InventedPhotos(string folder)
    {
        Photos = Directory.CreateDirectory(Path.Combine(folder, "in")).FullName;
        var answer = Directory.CreateDirectory(Path.Combine(folder, "answer")).FullName;
        Views = [.. Enumerable.Range(0, 24).Select(i =>
        {
            // Around the middle of the room, a little up and down in turn. The camera of COLMAP has Y down.
            var (around, pitch) = (i * MathF.Tau / 12, i < 12 ? -0.35f : 0.35f);
            var ahead = new Vector3(MathF.Sin(around) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(around) * MathF.Cos(pitch));
            var right = Vector3.Normalize(Vector3.Cross(ahead, Vector3.UnitY));
            var down = Vector3.Cross(ahead, right);
            var turn = Quaternion.CreateFromRotationMatrix(new(right.X, right.Y, right.Z, 0, down.X, down.Y, down.Z, 0, ahead.X, ahead.Y, ahead.Z, 0, 0, 0, 0, 1));
            return ($"{i + 1:0000}.jpg", turn, (Low + High) / 2 - ahead * 0.8f);
        })];

        var depths = Directory.CreateDirectory(Path.Combine(answer, "depth")).FullName;
        Parallel.ForEach(Views, view =>
        {
            var (pixels, depth) = (new byte[Width * Height * 3], new float[Width * Height]);
            for (var i = 0; i < depth.Length; i++)
            {
                var ray = Vector3.Transform(new((i % Width + 0.5f - Width / 2) / Focal, (i / Width + 0.5f - Height / 2) / Focal, 1), view.Turn);
                depth[i] = Hit(view.Position, ray);
                var p = (view.Position + ray * depth[i]) * 4;
                var tile = (int)MathF.Floor(p.X + 0.01f) * 7 + (int)MathF.Floor(p.Y + 0.01f) * 13 + (int)MathF.Floor(p.Z + 0.01f) * 29;
                for (var c = 0; c < 3; c++)
                    pixels[i * 3 + c] = (byte)(60 + (tile * (31 + c * 17) & 127));
                depth[i] *= Model.Scale;
            }
            var file = Path.Combine(Photos, "photo-" + view.Name);
            new Image(Width, Height, pixels).SaveJpeg(file);
            File.WriteAllBytes(file, WithExif(File.ReadAllBytes(file), 1));
            using var map = File.Create(Path.Combine(depths, view.Name + ".geometric.bin"));
            map.Write(Encoding.ASCII.GetBytes($"{Width}&{Height}&1&"));
            map.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(depth.AsSpan()));
        });

        WriteModel(Directory.CreateDirectory(Path.Combine(answer, "sparse")).FullName);
        Colmap = Path.Combine(folder, "colmap");
        File.WriteAllText(Colmap, $$"""
            #!/bin/sh
            # A real one cannot run where neither its programs nor a graphics card exist.
            set -e
            case $1 in
            help) echo "with CUDA" ;;
            feature_extractor) echo focal >matches.db ;;
            exhaustive_matcher) test -f matches.db ;;
            mapper) mkdir -p sparse/0 && cp "{{answer}}"/sparse/* sparse/0/ ;;
            matches_importer) test -f matches.db && test -s group.txt ;;
            point_triangulator)
              # A real one crashes now and then. The next one has to work.
              if ! test -f crashed; then touch crashed; exit 134; fi
              for a; do case $before in --input_path) from=$a ;; --output_path) to=$a ;; esac; before=$a; done
              # What the phone noted has to arrive.
              if [ "$from" = noted ]; then cp noted/images.txt "{{answer}}"/noted.txt; else test -s "$from/images.txt"; fi
              cp "{{answer}}"/sparse/* "$to/" ;;
            image_undistorter)
              for a; do case $before in --output_path) to=$a ;; esac; before=$a; done
              mkdir -p "$to/sparse" "$to/images" && cp sparse/0/* "$to/sparse/" && cp images/* "$to/images/" ;;
            patch_match_stereo) mkdir -p dense/stereo/depth_maps && cp "{{answer}}"/depth/* dense/stereo/depth_maps/ ;;
            *) exit 1 ;;
            esac
            """.Replace("\r", ""));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Colmap, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    static float Hit(Vector3 from, Vector3 ray)
    {
        var far = float.MaxValue;
        for (var i = 0; i < 3; i++)
            if (ray[i] != 0)
                far = MathF.Min(far, ((ray[i] > 0 ? High[i] : Low[i]) - from[i]) / ray[i]);
        return far;
    }

    /// The pixel of a place in the room.
    public (double X, double Y) See(int view, Vector3 place)
    {
        var p = Vector3.Transform(place - Views[view].Position, Quaternion.Conjugate(Views[view].Turn));
        return (p.X / p.Z * Focal + Width / 2, p.Y / p.Z * Focal + Height / 2);
    }

    void WriteModel(string folder)
    {
        using (var file = new BinaryWriter(File.Create(Path.Combine(folder, "cameras.bin"))))
        {
            file.Write(1UL);
            file.Write(1);
            file.Write(1);
            file.Write((ulong)Width);
            file.Write((ulong)Height);
            foreach (var v in new double[] { Focal, Focal, Width / 2, Height / 2 })
                file.Write(v);
        }
        using (var file = new BinaryWriter(File.Create(Path.Combine(folder, "points3D.bin"))))
        {
            file.Write(200UL);
            for (var i = 0; i < 200; i++)
            {
                file.Write((long)i);
                var place = Model.Apply(Low + new Vector3(i % 20 * 0.25f, 0, i / 20 * 0.4f));
                foreach (var v in new double[] { place.X, place.Y, place.Z })
                    file.Write(v);
                file.Write(new byte[3]);
                file.Write(0.5);
                file.Write(3UL);
                file.Write(new byte[24]);
            }
        }
        using (var file = new BinaryWriter(File.Create(Path.Combine(folder, "images.bin"))))
        {
            file.Write((ulong)Views.Length);
            for (var i = 0; i < Views.Length; i++)
            {
                var turn = Quaternion.Conjugate(Model.Turn * Views[i].Turn);
                var move = -Vector3.Transform(Model.Apply(Views[i].Position), turn);
                file.Write(i + 1);
                foreach (var v in new double[] { turn.W, turn.X, turn.Y, turn.Z, move.X, move.Y, move.Z })
                    file.Write(v);
                file.Write(1);
                file.Write(Encoding.ASCII.GetBytes(Views[i].Name + "\0"));
                file.Write(0UL);
            }
        }
    }

    /// Adds what a phone writes into a photo: orientation, serial number, focal length and place.
    public static byte[] WithExif(byte[] jpeg, ushort orientation)
    {
        using var tiff = new MemoryStream();
        using var file = new BinaryWriter(tiff);
        void Entry(ushort tag, ushort kind, int count, int value)
        {
            file.Write(tag);
            file.Write(kind);
            file.Write(count);
            file.Write(value);
        }
        file.Write("II*\0"u8);
        file.Write(8);
        file.Write((ushort)4);
        Entry(0x010F, 2, 8, 200);
        Entry(0x0112, 3, 1, orientation);
        Entry(0x8769, 4, 1, 100);
        Entry(0x8825, 4, 1, 130);
        file.Write(0);
        tiff.Position = 100;
        file.Write((ushort)1);
        Entry(0xA405, 3, 1, 22);
        file.Write(0);
        tiff.Position = 130;
        file.Write((ushort)4);
        Entry(1, 2, 2, 'S');
        Entry(2, 5, 3, 210);
        Entry(3, 2, 2, 'E');
        Entry(4, 5, 3, 234);
        file.Write(0);
        tiff.Position = 200;
        file.Write("SERIAL7\0"u8);
        tiff.Position = 210;
        foreach (var number in new[] { 12, 1, 30, 1, 0, 1, 45, 1, 15, 1, 0, 1 })
            file.Write(number);
        byte[] content = [.. "Exif\0\0"u8, .. tiff.ToArray()];
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(content.Length + 2 >> 8), (byte)(content.Length + 2), .. content, .. jpeg.AsSpan(2)];
    }
}
