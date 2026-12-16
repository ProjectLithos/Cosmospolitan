using System;
using Cosmos.Kernel.System.FileSystem;
using DevKernel.Shell;

namespace DevKernel.Commands;

/// <summary>Ordinary read-only file tools, bounded to two cached frames per input.</summary>
internal static class MappedFileCommands
{
    private const int Block = 4096;

    internal static void Register(CommandShell shell)
    {
        shell.Register("Files",
            new ShellCommand
            {
                Name = "mappack", Usage = "mappack <file>", MinArgs = 1, MaxArgs = 1,
                Description = "Measure private page compression and verify every restored byte",
                Execute = static (context, args) => Pack(Resolve(context, args[0])),
            },
            new ShellCommand
            {
                Name = "mappreview", Usage = "mappreview <file> <offset> <text>", MinArgs = 3, MaxArgs = 3,
                Description = "Preview an ASCII overwrite in memory and compare CRCs without changing the file",
                Execute = static (context, args) => Preview(Resolve(context, args[0]), args[1], args[2]),
            },
            new ShellCommand
            {
                Name = "mapcrc", Usage = "mapcrc <file>", MinArgs = 1, MaxArgs = 1,
                Description = "Calculate the CRC-32 of a file",
                Execute = static (context, args) => Checksum(Resolve(context, args[0])),
            },
            new ShellCommand
            {
                Name = "mapcmp", Usage = "mapcmp <file> <file>", MinArgs = 2, MaxArgs = 2,
                Description = "Compare two files and locate the first differing byte",
                Execute = static (context, args) => Compare(Resolve(context, args[0]),
                    Resolve(context, args[1])),
            },
            new ShellCommand
            {
                Name = "mapfind", Usage = "mapfind <file> <text>", MinArgs = 2, MaxArgs = 2,
                Description = "Find literal ASCII text and report its first byte offset",
                Execute = static (context, args) => Find(Resolve(context, args[0]), args[1]),
            });
    }

    private static string Resolve(ShellContext context, string path)
    {
        string full = context.ResolveNormalized(path);
        if (!context.IsAdministrator && (!full.StartsWith("/Users/", StringComparison.Ordinal) ||
            full.IndexOf('\\') >= 0))
        {
            Terminal.Error("Use a file on the Users volume.");
            return string.Empty;
        }

        return full;
    }

    private static int Open(VfsMappedFile map, string path)
    {
        if (path.Length == 0) { return 0; }
        int view = map.Open(path.AsSpan());
        if (view == 0) { Terminal.Error("Cannot map " + path); }
        return view;
    }

    private static bool Fetch(VfsMappedFile map, int view, int offset, byte[] buffer, int count)
    {
        if (map.Read(view, offset, buffer.AsSpan(0, count)) == count) { return true; }
        Terminal.Error("File read failed at byte " + offset);
        return false;
    }

    internal static uint ExtendCrc(uint crc, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
        }

        return crc;
    }

    private static bool Calculate(VfsMappedFile map, int view, out uint crc)
    {
        int length = map.Length(view);
        crc = uint.MaxValue;
        if (length < 0) { return false; }
        byte[] buffer = new byte[Block];
        for (int offset = 0; offset < length;)
        {
            int count = Math.Min(length - offset, Block);
            if (!Fetch(map, view, offset, buffer, count)) { return false; }
            crc = ExtendCrc(crc, buffer.AsSpan(0, count));
            offset += count;
        }

        crc = ~crc;
        return true;
    }

    private static void Checksum(string path)
    {
        using VfsMappedFile map = new(2, 0);
        int view = Open(map, path);
        if (view == 0 || !Calculate(map, view, out uint crc)) { return; }
        Terminal.Info("CRC-32 " + crc.ToString("X8") + "  " + map.Length(view) + " bytes  " + path);
    }

    private static void Pack(string path)
    {
        using VfsMappedFile file = new(2, 4);
        int root = Open(file, path);
        if (root == 0) { return; }
        byte[] input = new byte[Block];
        byte[] check = new byte[Block];
        int length = file.Length(root);
        int pages = 0;
        int compressed = 0;
        long payload = 0;
        for (int start = 0; start < length;)
        {
            int span = Math.Min(4 * Block, length - start);
            int copy = file.Fork(root, start, span, true);
            if (copy == 0) { Terminal.Error("Cannot create working view."); return; }
            for (int i = 0; i < span; i += Block)
            {
                int count = Math.Min(Block, span - i);
                if (!Fetch(file, root, start + i, input, count) || !file.Write(copy, i, input.AsSpan(0, count)))
                {
                    Terminal.Error("Cannot stage page.");
                    return;
                }

                pages++;
            }

            int released = file.Compress(copy, 4);
            if (released < 0 || !file.Residency(out _, out int cold, out int bytes, out _) || cold != released)
            {
                Terminal.Error("Compression accounting failed.");
                return;
            }

            compressed += cold;
            payload += bytes;
            for (int i = 0; i < span; i += Block)
            {
                int count = Math.Min(Block, span - i);
                if (!Fetch(file, root, start + i, input, count) || !Fetch(file, copy, i, check, count) ||
                    !input.AsSpan(0, count).SequenceEqual(check.AsSpan(0, count)))
                {
                    Terminal.Error("Round trip failed at byte " + (start + i));
                    return;
                }
            }

            if (!file.Unmap(copy)) { Terminal.Error("Cannot retire working view."); return; }
            start += span;
        }

        Terminal.Info("Verified " + pages + " pages, compressed " + compressed +
            ", packed payload " + payload + " bytes. File unchanged.");
    }

    private static void Preview(string path, string position, string text)
    {
        if (path.Length == 0) { return; }
        if (text.Length == 0 || text.Length > Block || position.Length == 0)
        {
            Terminal.Error("Use a decimal byte offset and 1 to 4096 ASCII characters.");
            return;
        }

        int offset = 0;
        for (int i = 0; i < position.Length; i++)
        {
            int digit = position[i] - '0';
            if (digit < 0 || digit > 9 || offset > (int.MaxValue - digit) / 10)
            {
                Terminal.Error("Invalid byte offset.");
                return;
            }

            offset = offset * 10 + digit;
        }

        byte[] data = new byte[text.Length];
        for (int i = 0; i < data.Length; i++)
        {
            if (text[i] > 127) { Terminal.Error("Use ASCII text."); return; }
            data[i] = (byte)text[i];
        }

        using VfsMappedFile map = new(2, 2);
        int source = Open(map, path);
        if (source == 0) { return; }
        int length = map.Length(source);
        if (offset > length - data.Length)
        {
            Terminal.Error("The proposed overwrite extends past the end of the file.");
            return;
        }

        int edit = map.Fork(source, 0, length, true);
        int checkpoint = map.Fork(source, 0, length, true);
        if (edit == 0 || checkpoint == 0 || !map.Seal(checkpoint) || !map.Write(edit, offset, data) ||
            !map.Merge(source, checkpoint, edit, out _) || !map.Unmap(edit))
        {
            Terminal.Error("Could not prepare the private preview.");
            return;
        }

        if (!Calculate(map, checkpoint, out uint before) || !Calculate(map, source, out uint after)) { return; }
        Terminal.Info("Original CRC-32 " + before.ToString("X8") + "  Preview CRC-32 " + after.ToString("X8"));
        Terminal.Info("Preview discarded. The file is unchanged.");
    }

    private static void Compare(string first, string second)
    {
        using VfsMappedFile a = new(2, 0);
        using VfsMappedFile b = new(2, 0);
        int left = Open(a, first);
        if (left == 0) { return; }
        int right = Open(b, second);
        if (right == 0) { return; }
        int n = a.Length(left);
        int m = b.Length(right);
        int limit = Math.Min(n, m);
        byte[] x = new byte[Block];
        byte[] y = new byte[Block];
        for (int offset = 0; offset < limit;)
        {
            int count = Math.Min(limit - offset, Block);
            if (!Fetch(a, left, offset, x, count) || !Fetch(b, right, offset, y, count)) { return; }
            for (int i = 0; i < count; i++)
            {
                if (x[i] != y[i])
                {
                    Terminal.Info("First difference at byte " + (offset + i) + " ("
                        + x[i].ToString("X2") + " and " + y[i].ToString("X2") + ")");
                    return;
                }
            }

            offset += count;
        }

        Terminal.Info(n == m ? "Identical, " + n + " bytes" :
            "Common prefix of " + limit + " bytes. Lengths " + n + " and " + m);
    }

    // Carry the KMP match length across boundaries, including overlapping prefixes.
    private static void Find(string path, string text)
    {
        if (text.Length == 0 || text.Length > 4096)
        {
            Terminal.Error("Supply between 1 and 4096 ASCII characters.");
            return;
        }

        int[] prefix = new int[text.Length];
        int matched = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] > 127) { Terminal.Error("Only ASCII search text is supported."); return; }
            if (i == 0) { continue; }
            while (matched > 0 && text[i] != text[matched]) { matched = prefix[matched - 1]; }
            if (text[i] == text[matched]) { matched++; }
            prefix[i] = matched;
        }

        using VfsMappedFile map = new(2, 0);
        int view = Open(map, path);
        if (view == 0) { return; }
        int length = map.Length(view);
        byte[] buffer = new byte[Block];
        matched = 0;
        for (int offset = 0; offset < length;)
        {
            int count = Math.Min(length - offset, Block);
            if (!Fetch(map, view, offset, buffer, count)) { return; }
            for (int i = 0; i < count; i++)
            {
                byte value = buffer[i];
                while (matched > 0 && value != text[matched]) { matched = prefix[matched - 1]; }
                if (value == text[matched]) { matched++; }
                if (matched == text.Length)
                {
                    Terminal.Info("First match at byte " + (offset + i + 1 - matched));
                    return;
                }
            }

            offset += count;
        }

        Terminal.Info("No match");
    }
}
