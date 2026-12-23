// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Text.RegularExpressions;
using DumpMiner.Dumps;
using DumpMiner.Modules;

namespace DumpMiner.Symbols;

/// <summary>
/// The package on nuget.org with one version of a shared framework for one system, which <c>dotnet publish</c> takes a
/// self-contained app's runtime from. It holds the very files of the framework's installation, for that system alone.
/// </summary>
/// <param name="Id">The package's ID, such as <c>Microsoft.NETCore.App.Runtime.linux-x64</c>.</param>
/// <param name="Version">Its version, which is the framework's.</param>
internal sealed partial record RuntimePackage(string Id, string Version)
{
    // The largest file of a framework is about 20 MB.
    private const long MaxFileBytes = 256L * 1024 * 1024;

    /// <summary>The package with the framework file a dump records at <paramref name="path"/>; null for a file of no shared framework, or a system without packages.</summary>
    /// <param name="path">The file, in <c>shared/&lt;framework&gt;/&lt;version&gt;</c> of a .NET installation.</param>
    /// <param name="machine">The machine of the file's PE header, which for ReadyToRun code also tells the system.</param>
    /// <param name="musl">Whether a Linux process ran on musl, as on Alpine, not on glibc.</param>
    public static RuntimePackage? Of(string path, ushort machine, bool musl)
    {
        (string processor, string? os) = ModuleImageReader.MachineOf(machine);
        string? system = os switch
        {
            null => "win",
            "Linux" => musl ? "linux-musl" : "linux",
            "macOS" => "osx",
            _ => null,
        };
        string? architecture = processor switch
        {
            "AMD64" => "x64",
            "ARM64" => "arm64",
            "ARMNT" => "arm",
            "I386" => "x86",
            _ => null,
        };
        return system is not null && architecture is not null && FrameworkFile.Match(path) is { Success: true } file
            ? new RuntimePackage($"{file.Groups["framework"].ValueSpan}.Runtime.{system}-{architecture}", file.Groups["version"].Value)
            : null;
    }

    /// <summary>Reads the framework's file <paramref name="fileName"/> out of the package.</summary>
    public static SymbolFileParts File(string fileName) => (package, destination) =>
    {
        try
        {
            using var zip = new ZipArchive(new ServerFileStream(package), ZipArchiveMode.Read);
            ZipArchiveEntry entry = zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("runtimes/", StringComparison.Ordinal) && e.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"the package does not hold {fileName}.");
            if (entry.Length > MaxFileBytes)
            {
                throw new InvalidDataException($"{fileName} is over the {MaxFileBytes} byte limit.");
            }

            using Stream content = entry.Open();
            content.CopyTo(destination);
        }
        catch (InvalidDataException ex) when (ex.InnerException is IOException cut and not EndOfStreamException)
        {
            // ZipArchive calls the package corrupt when the connection is cut while it reads the list of files.
            throw new IOException(cut.Message, cut);
        }
    };

    // The parts go into a request, so only the names Microsoft gives them pass.
    [GeneratedRegex(@"[/\\]shared[/\\](?<framework>Microsoft\.(NETCore|AspNetCore|WindowsDesktop)\.App)[/\\](?<version>[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?)[/\\][^/\\]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex FrameworkFile { get; }

    /// <summary>A server's file as a stream, read ahead in blocks since each read is a request.</summary>
    private sealed class ServerFileStream(IServerFile file) : Stream
    {
        private const int BlockBytes = 256 * 1024;

        // A zip file's list of files is at its end and is read backwards, then forwards. The packages' are about 30 KB.
        private const int TailBytes = 64 * 1024;

        private byte[] _block = [];
        private long _start;

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length { get; } = file.Length;

        public override long Position { get; set; }

        public override int Read(Span<byte> buffer)
        {
            if (Position >= Length || buffer.IsEmpty)
            {
                return 0;
            }

            if (Position < _start || Position >= _start + _block.Length)
            {
                _start = Position >= Length - TailBytes ? Math.Max(0, Length - TailBytes) : Position;
                _block = file.Read(_start, (int)Math.Min(BlockBytes, Length - _start));
            }

            ReadOnlySpan<byte> held = _block.AsSpan((int)(Position - _start));
            int count = Math.Min(held.Length, buffer.Length);
            held[..count].CopyTo(buffer);
            Position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
