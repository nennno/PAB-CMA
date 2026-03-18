namespace PAB.CMA;

public class FileMover
{
    private readonly ILogger<FileMover> _logger;

    public FileMover(ILogger<FileMover> logger)
    {
        _logger = logger;
    }

    public async Task MoveToProcessedAsync(string filePath, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(filePath)!;
        var processedDir = Path.Combine(dir, "processed");
        Directory.CreateDirectory(processedDir);
        var dest = Path.Combine(processedDir, Path.GetFileName(filePath));
        await MoveAsync(filePath, dest, ct);
    }

    public async Task MoveToErrorAsync(string filePath, Exception ex, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(filePath)!;
        var errorDir = Path.Combine(dir, "error");
        Directory.CreateDirectory(errorDir);
        var dest = Path.Combine(errorDir, Path.GetFileName(filePath));
        try
        {
            await MoveAsync(filePath, dest, ct);
        }
        finally
        {
            var err = dest + ".err.txt";
            var msg = $"{DateTimeOffset.Now:O}: {ex}";
            await File.WriteAllTextAsync(err, msg, ct);
        }
    }

    private static async Task MoveAsync(string src, string dest, CancellationToken ct)
    {
        // Ensure target is not locked and file is readable
        using (FileStream sourceStream = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // simply close to ensure readable
        }
        if (File.Exists(dest))
        {
            File.Delete(dest);
        }
        await Task.Run(() => File.Move(src, dest), ct);
    }
}
