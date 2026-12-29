using Soyka.Core.Data;
using Xunit;

namespace Soyka.Core.Tests;

public class PortableModeTests
{
    [Fact]
    public void DefaultUsesLocalAppData()
    {
        var app = Path.Combine(Path.GetTempPath(), "soyka-portable-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(app);
        try
        {
            var root = PortableMode.ResolveBaseRoot(app, @"C:\Users\test\AppData\Local", Array.Empty<string>());
            Assert.Equal(Path.Combine(@"C:\Users\test\AppData\Local", "Soyka"), root);
        }
        finally { Directory.Delete(app, true); }
    }

    [Fact]
    public void SwitchAndFlagSelectPortableFolder()
    {
        var app = Path.Combine(Path.GetTempPath(), "soyka-portable-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(app);
        try
        {
            var viaSwitch = PortableMode.ResolveBaseRoot(app, @"C:\Local", new[] { "--portable" });
            Assert.Equal(Path.Combine(app, PortableMode.DataDirName), viaSwitch);
            Assert.True(PortableMode.HasPortableFlag(new[] { "--PROFILE", "work", "--PORTABLE" }));

            File.WriteAllText(Path.Combine(app, PortableMode.FlagFileName), "");
            var viaFlag = PortableMode.ResolveBaseRoot(app, @"C:\Local", Array.Empty<string>());
            Assert.Equal(Path.Combine(app, PortableMode.DataDirName), viaFlag);
            Assert.True(PortableMode.IsPortable(app, Array.Empty<string>()));
        }
        finally { Directory.Delete(app, true); }
    }
}
