using Xunit;

namespace PixelCanvas.Tests;

public class UpdateInstallerTests
{
    [Fact]
    public void VerifySigner_UnsignedPackageRejectedWhenPinConfigured()
    {
        using var dir = new TempDir();
        string file = dir.File("unsigned-setup.exe");
        File.WriteAllText(file, "not an installer");
        string? old = Environment.GetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv);
        try
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv, "0123456789ABCDEF0123456789ABCDEF01234567");
            Assert.Throws<UpdateException>(() => UpdateInstaller.VerifySigner(file));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv, old);
        }
    }

    [Fact]
    public void VerifySigner_InvalidThumbprintFormatRejected()
    {
        using var dir = new TempDir();
        string file = dir.File("unsigned-setup.exe");
        File.WriteAllText(file, "not an installer");
        string? old = Environment.GetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv);
        try
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv, "BAD-THUMBPRINT");
            Assert.Throws<UpdateException>(() => UpdateInstaller.VerifySigner(file));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv, old);
        }
    }

    [Fact]
    public void VerifySigner_NoPinDoesNotRequireSignature()
    {
        using var dir = new TempDir();
        string file = dir.File("unsigned-setup.exe");
        File.WriteAllText(file, "not an installer");
        string? old = Environment.GetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv);
        try
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv, null);
            Assert.True(UpdateInstaller.VerifySigner(file));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateInstaller.SignerThumbprintEnv, old);
        }
    }
}
