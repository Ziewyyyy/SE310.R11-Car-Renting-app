using System.Diagnostics;
using System.ComponentModel;

namespace CarRentalAPI.Services;

public sealed class ContractPdfException : Exception
{
    public ContractPdfException() : base("Contract PDF conversion failed.") { }
}

public static class ContractPdfConverter
{
    private static readonly SemaphoreSlim Slots = new(2);

    public static async Task<byte[]> ConvertAsync(byte[] source, CancellationToken cancellationToken)
    {
        if (source.AsSpan().StartsWith("%PDF-"u8)) return source;
        await Slots.WaitAsync(cancellationToken);
        string? folder = null;
        try
        {
            folder = Path.Combine(Path.GetTempPath(), "rento-contract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var input = Path.Combine(folder, "contract.docx");
            var output = Path.Combine(folder, "contract.pdf");
            await File.WriteAllBytesAsync(input, source, cancellationToken);
            var executable = Environment.GetEnvironmentVariable("RENTO_SOFFICE_PATH");
            if (string.IsNullOrWhiteSpace(executable))
            {
                executable = OperatingSystem.IsWindows()
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe")
                    : "soffice";
            }
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("-env:UserInstallation=" + new Uri(Path.Combine(folder, "profile")).AbsoluteUri);
            foreach (var arg in new[] { "--headless", "--convert-to", "pdf:writer_pdf_Export", "--outdir", folder, input })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new ContractPdfException();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
                throw new ContractPdfException();
            }
            if (process.ExitCode != 0 || !File.Exists(output)) throw new ContractPdfException();
            var pdf = await File.ReadAllBytesAsync(output, cancellationToken);
            if (!pdf.AsSpan().StartsWith("%PDF-"u8)) throw new ContractPdfException();
            return pdf;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        { throw new ContractPdfException(); }
        finally
        {
            try { if (folder != null) Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Slots.Release();
        }
    }
}
