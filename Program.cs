using System.Globalization;
using System.Text;

// English dates everywhere, also where the system has another language: typed dates are read in English too
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (OperatingSystem.IsWindows()) Console.OutputEncoding = new UTF8Encoding(false); // for lines and emoji

return new Calterm.App().Main(args);
