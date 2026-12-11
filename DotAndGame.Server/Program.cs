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
    using RSA key = RSA.Create(2048);
    var request = new CertificateRequest("CN=GnomiVred", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    DateTimeOffset now = DateTimeOffset.UtcNow;
    using X509Certificate2 temporary = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(7));
    // Schannel needs a key in the user key store for the lifetime of the certificate.
    string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    byte[] pfx = temporary.Export(X509ContentType.Pkcs12, password);
    using X509Certificate2 certificate =
        X509CertificateLoader.LoadPkcs12(pfx, password, X509KeyStorageFlags.UserKeySet);
    CryptographicOperations.ZeroMemory(pfx);
    Console.WriteLine($"Отпечаток TLS (SHA-256): {certificate.GetCertHashString(HashAlgorithmName.SHA256)}");
    await new TcpGameServer(8888, certificate).RunAsync(shutdown.Token);
}
catch (SocketException ex)
{
    Console.Error.WriteLine($"Ошибка сервера: {ex.Message}");
    return 1;
}

return 0;
