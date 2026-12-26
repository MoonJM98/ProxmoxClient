using System.Security.Cryptography;
using System.Text;
using ProxmoxClient.Core.Files;

namespace ProxmoxClient.Core.Tests;

/// <summary>SSH 키 — 암호로 잠근 키를 같은 암호로 다시 읽는지.</summary>
public sealed class SshKeyTests : IDisposable
{
    private readonly string _path = Path.Combine(Directory.CreateTempSubdirectory("ssh-key").FullName, "id_rsa");

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_path)!, recursive: true);

    [Theory]
    [InlineData("plain ascii")]
    [InlineData("한글 암호")]
    [InlineData("café 🔑")]
    public async Task Generated_rsa_key_opens_only_with_its_passphrase(string passphrase)
    {
        var key = await SshKeySetup.GenerateAsync(_path, SshKeyType.Rsa3072, passphrase, null);

        Assert.Equal(key.PublicKey, SshKeySetup.ReadPublicKey(_path, passphrase));
        Assert.Throws<SftpPassphraseException>(() => SshKeySetup.ReadPublicKey(_path, passphrase + "!"));
        Assert.Throws<SftpPassphraseException>(() => SshKeySetup.ReadPublicKey(_path, "틀린 암호"));
        Assert.Throws<SftpPassphraseRequiredException>(() => SshKeySetup.ReadPublicKey(_path, null));
    }

    /// <summary>옛 PKCS#12 방식(openssl pkcs8 -v1)은 암호를 UTF-16 으로 쓴다.</summary>
    [Theory]
    [InlineData("plain ascii")]
    [InlineData("한글 암호")]
    public void Old_pkcs12_key_opens_with_its_passphrase(string passphrase)
    {
        using var rsa = RSA.Create(2048);
        File.WriteAllText(_path, rsa.ExportEncryptedPkcs8PrivateKeyPem(passphrase,
            new PbeParameters(PbeEncryptionAlgorithm.TripleDes3KeyPkcs12, HashAlgorithmName.SHA1, 2048)));

        Assert.StartsWith("ssh-rsa ", SshKeySetup.ReadPublicKey(_path, passphrase));
        Assert.Throws<SftpPassphraseException>(() => SshKeySetup.ReadPublicKey(_path, "틀린 암호"));
    }

    /// <summary>글자 하나를 한 바이트로 넣은 암호 — 서유럽어 Windows 콘솔의 openssl 이 이렇게 만든다.</summary>
    [Fact]
    public void Latin1_passphrase_key_opens()
    {
        using var rsa = RSA.Create(2048);
        File.WriteAllText(_path, rsa.ExportEncryptedPkcs8PrivateKeyPem(Encoding.Latin1.GetBytes("café"),
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2048)));

        Assert.StartsWith("ssh-rsa ", SshKeySetup.ReadPublicKey(_path, "café"));
    }
}
