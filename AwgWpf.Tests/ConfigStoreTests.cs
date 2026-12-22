using System.IO;
using System.Text;
using AwgWpf.Coupling;
using AwgWpf.Infrastructure.Storage;
using AwgWpf.Io;
using AwgWpf.Motor;

namespace AwgWpf.Tests;

public sealed class ConfigStoreTests
{
    [Fact]
    public void RuntimeConfigurationIsSeparatedFromPublishedTemplates()
    {
        Assert.Equal(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Data", "Configuration")),
            Path.GetFullPath(AppPaths.ConfigurationDirectory));
        Assert.NotEqual(
            Path.GetFullPath(AppPaths.LegacyConfigurationDirectory),
            Path.GetFullPath(AppPaths.ConfigurationDirectory));
    }

    [Fact]
    public void OpticalAngleStorePersistsUniformAngleSettings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-optical-angle-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "OpticalAngle.ini");

        try
        {
            var store = new OpticalAngleStore(path);
            store.Save(new[]
            {
                new OpticalAngleProfile
                {
                    Name = "均匀角度",
                    UniformAngleSpanMm = 42.5,
                    UniformAngleOutputSpacingMicrons = 125.5,
                    UniformAngleCorrectionLimitDeg = 0.15,
                    UniformAngleTimeoutSeconds = 90
                }
            });

            var loaded = Assert.Single(new OpticalAngleStore(path).Load());
            Assert.Equal(42.5, loaded.UniformAngleSpanMm, 4);
            Assert.Equal(125.5, loaded.UniformAngleOutputSpacingMicrons, 4);
            Assert.Equal(0.15, loaded.UniformAngleCorrectionLimitDeg, 4);
            Assert.Equal(90, loaded.UniformAngleTimeoutSeconds);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MotorConfigRoundTripsThroughAtomicGbkWrite()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var directory = Path.Combine(Path.GetTempPath(), "awg-config-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "Motor.ini");

        try
        {
            var store = new MotorConfigStore(path);
            store.Save(new[]
            {
                new AxisConfig
                {
                    Key = "Input X",
                    DisplayName = "输入X",
                    Channel = 2,
                    Model = "KXL",
                    Kind = AxisKind.Rotary,
                    TypeText = "高精度旋转轴",
                    InvertDirection = true,
                    HomeMethod = HomeMethod.Origin,
                    HomeOrder = 1
                }
            });

            var loaded = new MotorConfigStore(path).Load();
            var axis = Assert.Single(loaded);
            Assert.Equal("输入X", axis.DisplayName);
            Assert.Equal(2, axis.Channel);
            Assert.Equal(AxisKind.Rotary, axis.Kind);
            Assert.Equal("高精度旋转轴", axis.TypeText);
            Assert.True(axis.InvertDirection);
            Assert.Equal(1, axis.HomeOrder);
            Assert.False(File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void IoConfigCacheReturnsCurrentPersistedValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-io-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "IO.ini");

        try
        {
            var first = new IoConfigStore(path);
            var rows = first.Load();
            rows[0] = rows[0] with { Name = "首次名称" };
            first.Save(rows);

            var second = new IoConfigStore(path);
            var loaded = second.Load();
            Assert.Equal("首次名称", loaded[0].Name);
            loaded[0] = loaded[0] with { Name = "第二次名称" };
            first.Save(loaded);

            var reloaded = second.Load();
            Assert.Equal("第二次名称", reloaded[0].Name);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ModelStorePreservesFreeFormTypeText()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-model-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "AxisModels.ini");

        try
        {
            var store = new AxisModelStore(path);
            store.Save(new[]
            {
                new AxisModelPreset
                {
                    Model = "定制伺服",
                    Kind = AxisKind.Rotary,
                    TypeText = "角度旋转执行器",
                    PulseFactor = 123.45
                }
            });

            var loaded = Assert.Single(store.Load());
            Assert.Equal("定制伺服", loaded.Model);
            Assert.Equal("角度旋转执行器", loaded.TypeText);
            Assert.Equal(AxisKind.Rotary, loaded.Kind);
            Assert.Equal(123.45, loaded.PulseFactor, 6);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
