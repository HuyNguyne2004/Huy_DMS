using System.Text;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Unit tests for FileSignatureInspector.Detect.
/// Each test supplies the minimum bytes required to trigger a decision.
/// </summary>
public sealed class FileSignatureInspectorTests
{
    // ── Blocked groups ─────────────────────────────────────────────────────────

    [Fact]
    public void PeExe_IsBlocked()
    {
        byte[] head = { 0x4D, 0x5A, 0x90, 0x00 }; // MZ header
        FileSignatureInspector.Detect(head).Should().Be("PE");
    }

    [Fact]
    public void Elf_IsBlocked()
    {
        byte[] head = { 0x7F, 0x45, 0x4C, 0x46, 0x02, 0x01 }; // ELF64
        FileSignatureInspector.Detect(head).Should().Be("ELF");
    }

    [Fact]
    public void MachO_BigEndian32_IsBlocked()
    {
        byte[] head = { 0xFE, 0xED, 0xFA, 0xCE, 0x00 };
        FileSignatureInspector.Detect(head).Should().Be("MachO");
    }

    [Fact]
    public void MachO_BigEndian64_IsBlocked()
    {
        byte[] head = { 0xFE, 0xED, 0xFA, 0xCF, 0x00 };
        FileSignatureInspector.Detect(head).Should().Be("MachO");
    }

    [Fact]
    public void MachO_LittleEndian32_IsBlocked()
    {
        byte[] head = { 0xCE, 0xFA, 0xED, 0xFE, 0x00 };
        FileSignatureInspector.Detect(head).Should().Be("MachO");
    }

    [Fact]
    public void MachO_LittleEndian64_IsBlocked()
    {
        byte[] head = { 0xCF, 0xFA, 0xED, 0xFE, 0x00 };
        FileSignatureInspector.Detect(head).Should().Be("MachO");
    }

    [Fact]
    public void MachO_FatBinary_IsBlocked()
    {
        byte[] head = { 0xCA, 0xFE, 0xBA, 0xBE, 0x00 };
        FileSignatureInspector.Detect(head).Should().Be("MachO");
    }

    [Fact]
    public void Shebang_IsBlocked()
    {
        byte[] head = Encoding.ASCII.GetBytes("#!/bin/sh\n");
        FileSignatureInspector.Detect(head).Should().Be("Shebang");
    }

    [Fact]
    public void WindowsShortcut_IsBlocked()
    {
        byte[] head = { 0x4C, 0x00, 0x00, 0x00, 0x01, 0x14, 0x02, 0x00, 0x00 };
        FileSignatureInspector.Detect(head).Should().Be("WindowsShortcut");
    }

    [Fact]
    public void Msi_WithOleSignatureAndMsiStreams_IsBlocked()
    {
        // Build a minimal 64 KiB buffer with the OLE2 header and MSI stream names.
        var head = new byte[1024];
        head[0] = 0xD0; head[1] = 0xCF; head[2] = 0x11; head[3] = 0xE0;
        head[4] = 0xA1; head[5] = 0xB1; head[6] = 0x1A; head[7] = 0xE1;
        // Embed SummaryInformation and !_StringData as UTF-16LE
        var summary = Encoding.Unicode.GetBytes("SummaryInformation");
        var stringData = Encoding.Unicode.GetBytes("!_StringData");
        summary.CopyTo(head, 100);
        stringData.CopyTo(head, 200);
        FileSignatureInspector.Detect(head).Should().Be("MSI");
    }

    [Fact]
    public void Jar_WithManifest_IsBlocked()
    {
        var head = new byte[512];
        // ZIP local header
        head[0] = 0x50; head[1] = 0x4B; head[2] = 0x03; head[3] = 0x04;
        // Embed META-INF/MANIFEST.MF
        var manifest = Encoding.ASCII.GetBytes("META-INF/MANIFEST.MF");
        manifest.CopyTo(head, 30);
        FileSignatureInspector.Detect(head).Should().Be("AndroidOrJava");
    }

    [Fact]
    public void Apk_WithClassesDex_IsBlocked()
    {
        var head = new byte[512];
        head[0] = 0x50; head[1] = 0x4B; head[2] = 0x03; head[3] = 0x04;
        var dex = Encoding.ASCII.GetBytes("classes.dex");
        dex.CopyTo(head, 50);
        FileSignatureInspector.Detect(head).Should().Be("AndroidOrJava");
    }

    // ── Allowed types ──────────────────────────────────────────────────────────

    [Fact]
    public void Mp4Header_NotBlocked()
    {
        // 00 00 00 18 66 74 79 70 (ftyp box)
        byte[] head = { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D };
        FileSignatureInspector.Detect(head).Should().BeNull();
    }

    [Fact]
    public void PlainZipWithoutManifest_NotBlocked()
    {
        // Plain ZIP with no APK/JAR markers
        var head = new byte[200];
        head[0] = 0x50; head[1] = 0x4B; head[2] = 0x03; head[3] = 0x04;
        // Fill with some ZIP content that is not META-INF/MANIFEST.MF or classes.dex
        Encoding.ASCII.GetBytes("some-document.pdf").CopyTo(head, 30);
        FileSignatureInspector.Detect(head).Should().BeNull();
    }

    [Fact]
    public void PdfFile_NotBlocked()
    {
        byte[] head = Encoding.ASCII.GetBytes("%PDF-1.7\n");
        FileSignatureInspector.Detect(head).Should().BeNull();
    }

    [Fact]
    public void OleWithoutMsiStreams_DocExtension_NotBlocked()
    {
        // OLE2 header without MSI-specific stream names with a .doc extension → safe
        var head = new byte[200];
        head[0] = 0xD0; head[1] = 0xCF; head[2] = 0x11; head[3] = 0xE0;
        head[4] = 0xA1; head[5] = 0xB1; head[6] = 0x1A; head[7] = 0xE1;
        FileSignatureInspector.Detect(head, "report.doc").Should().BeNull();
    }

    [Fact]
    public void OleWithoutMsiStreams_XlsExtension_NotBlocked()
    {
        var head = new byte[200];
        head[0] = 0xD0; head[1] = 0xCF; head[2] = 0x11; head[3] = 0xE0;
        head[4] = 0xA1; head[5] = 0xB1; head[6] = 0x1A; head[7] = 0xE1;
        FileSignatureInspector.Detect(head, "data.xls").Should().BeNull();
    }

    [Fact]
    public void OleWithoutMsiStreams_UnknownExtension_IsBlocked()
    {
        // OLE2 without MSI streams but with an unknown extension → fallback blocks it
        var head = new byte[200];
        head[0] = 0xD0; head[1] = 0xCF; head[2] = 0x11; head[3] = 0xE0;
        head[4] = 0xA1; head[5] = 0xB1; head[6] = 0x1A; head[7] = 0xE1;
        FileSignatureInspector.Detect(head, "setup.msi").Should().Be("MSI");
    }

    [Fact]
    public void OleWithoutMsiStreams_NoFilename_NotBlocked()
    {
        // No filename passed → cannot apply extension fallback → not blocked
        var head = new byte[200];
        head[0] = 0xD0; head[1] = 0xCF; head[2] = 0x11; head[3] = 0xE0;
        head[4] = 0xA1; head[5] = 0xB1; head[6] = 0x1A; head[7] = 0xE1;
        FileSignatureInspector.Detect(head).Should().BeNull();
    }

    [Fact]
    public void EmptySpan_NotBlocked()
    {
        FileSignatureInspector.Detect(ReadOnlySpan<byte>.Empty).Should().BeNull();
    }
}
