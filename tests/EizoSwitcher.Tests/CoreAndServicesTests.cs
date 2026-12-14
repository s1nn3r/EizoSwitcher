using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EizoSwitcher;
using EizoSwitcher.Services;
using EizoSwitcher.UI;
using Xunit;

namespace EizoSwitcher.Tests;

public sealed class CoreAndServicesTests
{
    [Theory]
    [InlineData("sRGB", "sRGB", true)]
    [InlineData("sRGB", "srgb", true)]
    [InlineData("Adobe®RGB", "AdobeRGB", true)]
    [InlineData("BT.709", "bt709", true)]
    [InlineData("User 1", "user1", true)]
    [InlineData("CAL1", "CAL2", false)]
    public void SameModeName_MatchesLoosely(string a, string b, bool expected)
    {
        Assert.Equal(expected, Eizo.SameModeName(a, b));
    }

    [Fact]
    public void MonitorState_IndexOf_PrefersExactAndFallsBackToLoose()
    {
        var state = new MonitorState("12345678", "CG279X", ["User", "Adobe®RGB", "BT.709"], 1)
        {
            Enabled = [true, true, false],
        };

        Assert.Equal("Adobe®RGB", state.CurrentModeName);
        Assert.Equal(1, state.IndexOf("AdobeRGB"));
        Assert.Equal(2, state.IndexOf("bt.709"));
        Assert.Equal(-1, state.IndexOf("DCI-P3"));
        Assert.True(state.IsEnabled(0));
        Assert.False(state.IsEnabled(2));
        Assert.True(state.IsEnabled(5)); // out-of-range defaults to enabled
    }

    [Theory]
    [InlineData(@"C:\Program Files\Adobe\Photoshop.EXE", "Photoshop", "photoshop")]
    [InlineData("Battle.net.exe", "Battle.net", "battle.net")]
    [InlineData("  Resolve  ", "Resolve", "resolve")]
    public void ProcessNames_BaseAndNormalize(string input, string expectedBase, string expectedNorm)
    {
        Assert.Equal(expectedBase, ProcessNames.Base(input));
        Assert.Equal(expectedNorm, ProcessNames.Normalize(input));
    }

    [Fact]
    public void Edid_Parse_ExtractsManufacturerNameAndNumericSerial()
    {
        var raw = new byte[128];
        // Manufacturer "ENC" (E=5, N=14, C=3) -> (5<<10)|(14<<5)|3 = 0x15C3
        raw[8] = 0x15;
        raw[9] = 0xC3;
        // Product code 0x3041
        BitConverter.TryWriteBytes(raw.AsSpan(10), (ushort)0x3041);
        // Numeric serial 12345678
        BitConverter.TryWriteBytes(raw.AsSpan(12), 12345678u);
        // Descriptor 1 at offset 54: monitor name (0xFC) = "CG279X\n"
        raw[57] = 0xFC;
        Encoding.ASCII.GetBytes("CG279X\n      ").CopyTo(raw.AsSpan(59));

        var edid = Edid.Parse(raw);

        Assert.NotNull(edid);
        Assert.Equal("ENC", edid.Manufacturer);
        Assert.Equal((ushort)0x3041, edid.ProductCode);
        Assert.Equal("CG279X", edid.Name);
        Assert.Equal("12345678", edid.SerialText);
    }

    [Fact]
    public void Edid_Parse_IgnoresPlaceholderNumericSerialsAndPrefersTextDescriptor()
    {
        var raw = new byte[128];
        raw[8] = 0x15;
        raw[9] = 0xC3;
        BitConverter.TryWriteBytes(raw.AsSpan(12), 0x01010101u);

        var placeholder = Edid.Parse(raw);
        Assert.NotNull(placeholder);
        Assert.Null(placeholder.SerialText);

        // Add serial text descriptor (0xFF) at offset 72
        raw[75] = 0xFF;
        Encoding.ASCII.GetBytes("ABC98765\n    ").CopyTo(raw.AsSpan(77));
        var withText = Edid.Parse(raw);
        Assert.NotNull(withText);
        Assert.Equal("ABC98765", withText.SerialText);
    }

    [Fact]
    public void Edid_Parse_ReturnsNullForShortBuffer()
    {
        Assert.Null(Edid.Parse(new byte[64]));
    }

    [Theory]
    [InlineData("12345678", "CG279X", false)]
    [InlineData("WinDisc-1", "WinDisc", true)]
    [InlineData(@"\\.\DISPLAY1", "DISPLAY1", true)]
    [InlineData(@"DISPLAY\ENC3041\5&1234", "Generic", true)]
    public void DisplayInfo_IsVirtualDisplay(string id, string name, bool expected)
    {
        Assert.Equal(expected, DisplayInfo.IsVirtualDisplay(id, name));
    }

    [Fact]
    public void GameSettings_UpgradeExclusions_AddsNewDefaultsOnce()
    {
        var g = new GameSettings
        {
            ExcludedProcesses = ["chrome"],
            ExclusionsVersion = 0,
        };

        Assert.True(g.UpgradeExclusions());
        Assert.Equal(3, g.ExclusionsVersion);
        Assert.True(g.IsExcluded("acrobat"));
        Assert.True(g.IsExcluded("code"));

        // Removing a default stays removed on subsequent upgrades
        g.ExcludedProcesses.RemoveAll(x => ProcessNames.Normalize(x) == "acrobat");
        Assert.False(g.UpgradeExclusions());
        Assert.False(g.IsExcluded("acrobat"));
    }

    [Fact]
    public void ConfirmWindow_PlainText_StripsMarkdown()
    {
        string md = "### What's new\r\n\r\n**Fix** `code`\r\n- item one\r\n- item two";
        string plain = ConfirmWindow.PlainText(md);
        Assert.Equal("What's new\n\nFix code\n•  item one\n•  item two", plain);
    }

    [Fact]
    public void Localization_AllEmbeddedLanguagesHaveValidFormatPlaceholders()
    {
        var placeholderRx = new Regex(@"\{(\d+)(?::[^}]+)?\}");
        var asm = typeof(L).Assembly;

        foreach (var (code, _) in L.Languages)
        {
            if (code is "de" or "en") continue;
            using var stream = asm.GetManifestResourceStream($"Lang.{code}.json");
            Assert.NotNull(stream);

            using var doc = JsonDocument.Parse(stream);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                string en = prop.Name;
                string tr = prop.Value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(tr), $"{code}: empty translation for '{en}'");

                var enArgs = placeholderRx.Matches(en).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToArray();
                var trArgs = placeholderRx.Matches(tr).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToArray();
                Assert.True(enArgs.SequenceEqual(trArgs), $"{code}: placeholder mismatch for '{en}' -> '{tr}'");

                if (enArgs.Length > 0)
                {
                    object[] sampleArgs = Enumerable.Range(0, enArgs.Max() + 1).Select(i => (object)$"arg{i}").ToArray();
                    // Verify string.Format succeeds without throwing FormatException
                    _ = string.Format(tr, sampleArgs);
                }
            }
        }
    }

    [Fact]
    public void SwitchEngine_AllowsBorderlessFullscreen_SkipsBlackAndOffDisplays()
    {
        var games = new GameSettings
        {
            Actions = new Dictionary<string, string>
            {
                ["main"] = "sRGB",
                ["side1"] = DisplayAction.Black,
                ["side2"] = DisplayAction.Off,
            },
        };
        DisplayInfo Make(string id) => new(id, id, "EIZO", id, @"\\.\DISPLAY1", 0, 0, 1920, 1080, id == "main");

        Assert.True(SwitchEngine.AllowsBorderlessFullscreen(Make("main"), games));
        Assert.True(SwitchEngine.AllowsBorderlessFullscreen(Make("other"), games));
        Assert.True(SwitchEngine.AllowsBorderlessFullscreen(null, games));
        Assert.False(SwitchEngine.AllowsBorderlessFullscreen(Make("side1"), games));
        Assert.False(SwitchEngine.AllowsBorderlessFullscreen(Make("side2"), games));
    }

    [Fact]
    public void Localization_FormatFallbackHandlesBrokenTemplate()
    {
        // Even if a template had mismatched braces, L.T must not throw
        L.Set("en");
        string result = L.T("Wert {0}", "Value {0}", 42);
        Assert.Equal("Value 42", result);
    }
}
