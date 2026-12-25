using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>Live progress of a running scan.</summary>
public sealed class ScanningPage(Shell shell, string path, string name, AccessMode mode) : Page(shell)
{
    private readonly CancellationTokenSource _cancel = new();
    private ScanProgress _progress = new(0, 0, 0, 0, path, TimeSpan.Zero);
    private DriveUsage? _usage;

    public override string Title { get; } = $"Scanning {name}";

    public AccessMode Mode { get; } = mode;

    public string DetailText => $"{Shell.ModeName(Mode)}, {Texts.Time(_progress.Elapsed)}";

    public long Found => _progress.Bytes;

    public string FilesText => Texts.Number(_progress.Files);

    public string FoldersText => Texts.Number(_progress.Folders);

    public string IssuesText => Texts.Number(_progress.Issues);

    public string CurrentFolder => _progress.CurrentFolder;

    /// <summary>Only whole drives have a known end.</summary>
    public bool HasShare => _usage is not null;

    public double Share => _usage is null ? 0 : Texts.Share(_progress.Bytes, _usage.Used);

    public string ShareText => _usage is null ? "" : $"{Texts.Percent(Share)} of {ByteSize.Format(_usage.Used)} used on this drive";

    public bool IsCancelling => _cancel.IsCancellationRequested;

    public async Task<ScanResult> RunAsync()
    {
        _usage = await Task.Run(() => Shell.Platform.GetUsage(path));
        var progress = new Progress<ScanProgress>(Report);
        return await Scanner.ScanAsync(
            new ScanRequest(path, Mode, Shell.Platform.CreateLister(Mode), _usage), progress, _cancel.Token);
    }

    public void Cancel()
    {
        _cancel.Cancel();
        Changed(nameof(IsCancelling));
    }

    private void Report(ScanProgress progress)
    {
        _progress = progress;
        Changed("");
    }
}
