using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace RemoteControl;

public class Settings
{
    const int Iterations = 210_000;

    static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LanRemoteControl");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");
    static readonly string CertPath = Path.Combine(Folder, "cert.pfx");

    public int Port { get; set; } = 8443;
    public bool PreventSleep { get; set; } = true;
    public byte[]? PasswordSalt { get; set; }
    public byte[]? PasswordHash { get; set; }

    public static Settings Load() =>
        File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath))! : new Settings();

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }

    public void SetPassword(string password)
    {
        PasswordSalt = RandomNumberGenerator.GetBytes(16);
        PasswordHash = Hash(password, PasswordSalt);
    }

    public bool CheckPassword(string password) =>
        PasswordHash != null && CryptographicOperations.FixedTimeEquals(Hash(password, PasswordSalt!), PasswordHash);

    static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

    /// <summary>讀取自簽憑證;沒有或快到期時重新產生。</summary>
    public static X509Certificate2 LoadCertificate(IEnumerable<IPAddress> addresses)
    {
        if (File.Exists(CertPath))
        {
            var saved = X509CertificateLoader.LoadPkcs12FromFile(CertPath, null);
            if (saved.NotAfter > DateTime.Now.AddDays(7)) return saved;
            saved.Dispose();
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + Environment.MachineName, key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Environment.MachineName);
        names.AddDnsName("localhost");
        foreach (var address in addresses) names.AddIpAddress(address);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false)); // 伺服器驗證,iOS 必要

        // iOS 不接受效期超過 825 天的憑證
        using var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(800));
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(CertPath, cert.Export(X509ContentType.Pfx));
        return X509CertificateLoader.LoadPkcs12FromFile(CertPath, null);
    }
}
