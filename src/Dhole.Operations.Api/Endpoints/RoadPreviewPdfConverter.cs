using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;

namespace Dhole.Operations.Api.Endpoints;

// Convert only an in-memory DOCX produced by the pinned, reviewed template binder.
// Never accept arbitrary uploads, executable names, command arguments or paths.
internal static class RoadPreviewPdfConverter
{
    private static readonly SemaphoreSlim Slots = new(2, 2);
    private const int MaxBytes = 20 * 1024 * 1024;

    internal static void ValidatePackage(byte[] docx)
    {
        using var input = new MemoryStream(docx, writable: false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        if (archive.Entries.Count > 2000 || archive.Entries.Sum(x => x.Length) > 80L * 1024 * 1024)
            throw new InvalidDataException("ROAD_PDF_PACKAGE_TOO_LARGE");
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (name.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("word/embeddings/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("word/activeX/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ROAD_PDF_ACTIVE_CONTENT");
            if (!name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
            using var stream = entry.Open();
            var xml = XDocument.Load(stream);
            if (xml.Descendants(rel + "Relationship").Any(x =>
                string.Equals((string?)x.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("ROAD_PDF_EXTERNAL_RELATIONSHIP");
        }
        // DDE, INCLUDETEXT, INCLUDEPICTURE and related dynamic fields may resolve
        // external content even without an external OPC relationship.
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        foreach (var entry in archive.Entries.Where(e => e.FullName.StartsWith("word/", StringComparison.Ordinal) &&
            e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = entry.Open();
            var xml = XDocument.Load(stream);
            if (xml.Descendants(w + "altChunk").Any())
                throw new InvalidDataException("ROAD_PDF_DYNAMIC_CONTENT");
            var instructions = string.Concat(xml.Descendants(w + "instrText").Select(x => x.Value)) + " " +
                string.Join(" ", xml.Descendants(w + "fldSimple").Select(x => (string?)x.Attribute(w + "instr")));
            if (System.Text.RegularExpressions.Regex.IsMatch(instructions,
                @"\b(DDEAUTO|DDE|INCLUDETEXT|INCLUDEPICTURE|LINK|DATABASE|IMPORT|RD)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                throw new InvalidDataException("ROAD_PDF_DYNAMIC_CONTENT");
        }
    }

    internal static async Task<byte[]> ConvertAsync(byte[] docx, CancellationToken ct)
    {
        ValidatePackage(docx);
        if (!await Slots.WaitAsync(TimeSpan.FromSeconds(2), ct))
            throw new InvalidOperationException("ROAD_PDF_BUSY");
        DirectoryInfo? work = null;
        try
        {
            work = Directory.CreateTempSubdirectory("dhole-road-preview-");
            var input = Path.Combine(work.FullName, "document.docx");
            var output = Path.Combine(work.FullName, "document.pdf");
            await File.WriteAllBytesAsync(input, docx, ct);
            var profile = new Uri(Path.Combine(work.FullName, "profile") + Path.DirectorySeparatorChar).AbsoluteUri;
            var start = new ProcessStartInfo("/usr/bin/libreoffice")
            {
                WorkingDirectory = work.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            // Do not expose the API process's database, JWT or service credentials.
            start.Environment.Clear();
            start.Environment["PATH"] = "/usr/bin:/bin";
            start.Environment["HOME"] = work.FullName;
            start.Environment["TMPDIR"] = work.FullName;
            start.Environment["LANG"] = "C.UTF-8";
            foreach (var argument in new[] { "-env:UserInstallation=" + profile, "--headless", "--invisible",
                "--norestore", "--nodefault", "--convert-to", "pdf:writer_pdf_Export", "--outdir", work.FullName, input })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("ROAD_PDF_PROCESS_UNAVAILABLE");
            // Drain both streams without retaining document details or writing them to logs.
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException("ROAD_PDF_TIMEOUT");
            }
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length is <= 5 or > MaxBytes)
                throw new InvalidOperationException("ROAD_PDF_CONVERSION_FAILED");
            var result = await File.ReadAllBytesAsync(output, ct);
            if (!result.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
                throw new InvalidDataException("ROAD_PDF_INVALID_OUTPUT");
            return result;
        }
        finally
        {
            try { if (work is not null) work.Delete(recursive: true); }
            finally { Slots.Release(); }
        }
    }
}
