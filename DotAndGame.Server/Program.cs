using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotAndGame.Server;

Console.OutputEncoding = Encoding.UTF8;
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    shutdown.Cancel();
};

try
{
    string? certificatePath = Environment.GetEnvironmentVariable("GNOMIVRED_TLS_CERTIFICATE");
    bool local = string.IsNullOrWhiteSpace(certificatePath);
    using X509Certificate2? certificate = local
        ? FindDevelopmentCertificate()
        : X509CertificateLoader.LoadPkcs12FromFile(certificatePath!,
            Environment.GetEnvironmentVariable("GNOMIVRED_TLS_PASSWORD"), X509KeyStorageFlags.UserKeySet);
    if (certificate is null)
    {
        Console.Error.WriteLine("Для локальной игры выполните dotnet dev-certs https --trust и запустите сервер снова.");
        return 1;
    }
    if (!certificate.HasPrivateKey)
    {
        Console.Error.WriteLine("Сертификат сервера должен содержать закрытый ключ.");
        return 1;
    }
    await new TcpGameServer(local ? IPAddress.Loopback : IPAddress.Any, 8888, certificate).RunAsync(shutdown.Token);
}
catch (Exception ex) when (ex is SocketException or IOException or CryptographicException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Ошибка сервера: {ex.Message}");
    return 1;
}

return 0;

static X509Certificate2? FindDevelopmentCertificate()
{
    const string developmentCertificateOid = "1.3.6.1.4.1.311.84.1.1";
    using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
    store.Open(OpenFlags.ReadOnly);
    var certificates = store.Certificates;
    var matches = certificates.Find(X509FindType.FindByExtension, developmentCertificateOid, validOnly: true);
    X509Certificate2? selected = matches.FirstOrDefault(certificate => certificate.HasPrivateKey &&
        certificate.GetNameInfo(X509NameType.DnsName, false) == "localhost");
    foreach (X509Certificate2 certificate in matches)
    {
        if (!ReferenceEquals(certificate, selected))
            certificate.Dispose();
    }
    foreach (X509Certificate2 certificate in certificates)
        certificate.Dispose();
    return selected;
}
