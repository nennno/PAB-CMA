namespace PAB.CMA;

public class PrintingOptions
{
    public bool Enabled { get; set; } = false;
    public string? PrinterIp { get; set; }
    public int Port { get; set; } = 9100; // Raw TCP for Zebra
    public int Copies { get; set; } = 1;
    public string? TemplatePath { get; set; } = "Printing/template.zpl"; // relative to base dir by default

    // Connectivity tuning
    public int MaxAttempts { get; set; } = 3;
    public int ConnectTimeoutMs { get; set; } = 3000;
    public int RetryDelayMs { get; set; } = 500;
}
