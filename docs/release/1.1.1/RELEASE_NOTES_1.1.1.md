# FileCat 1.1.1

This security update addresses two .NET denial-of-service vulnerabilities. Self-contained packages bundle .NET 10.0.16. The terminal packages also include System.Text.Json 11.0.1. [CVE-2026-128145](https://msrc.microsoft.com/update-guide/vulnerability/CVE-2026-128145) · [CVE-2026-136570](https://msrc.microsoft.com/update-guide/vulnerability/CVE-2026-136570)

The framework-dependent Windows ZIP requires .NET 10.0.16 or a later .NET 10 patch. Install the latest [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) for your Windows architecture before upgrading that edition.

Close FileCat before upgrading. Run the new Windows installer over the existing installation, or update through APT, pacman or Scoop if you used one of those channels. For an AppImage or ZIP, download the new copy from [FileCat.eu](https://www.filecat.eu/download/) and follow the instructions for that package. Preview platforms retain the support limits documented in the [1.1.0 release notes](https://www.filecat.eu/releases/1.1.0/).

Ubuntu users of the terminal Snap can install the [signed Snap preview](https://www.filecat.eu/snap/), which already includes both fixes.
