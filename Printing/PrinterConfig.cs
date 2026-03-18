namespace PAB.CMA;

public class PrinterConfig
{
    public string TARGET { get; set; } = null!; // company identifier (code)
    public string? CompanyName { get; set; } // printable company name
    public string PrinterIp { get; set; } = null!;
    public int Port { get; set; } = 9100;
    public int Copies { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}

public class PrinterPnException
{
    public string PartNumber { get; set; } = null!;
    public string TARGET { get; set; } = null!;
    public int Copies { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}
