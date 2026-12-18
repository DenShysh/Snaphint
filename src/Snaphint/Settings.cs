using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Input;

namespace Snaphint
{
    /// <summary>
    /// User settings stored in %APPDATA%\Snaphint\settings.json.
    /// </summary>
    public sealed class Settings
    {
        public ModifierKeys HotkeyModifiers { get; set; } = ModifierKeys.Control | ModifierKeys.Shift;
        public Key HotkeyKey { get; set; } = Key.Q;
        /// <summary>Folder chosen in the tray menu; empty means the default (see Gallery.ResolveFolder).</summary>
        public string ScreenshotsFolder { get; set; } = "";

        /// <summary>Set once the user was told screenshots go to Pictures because the exe folder is read-only.</summary>
        public bool FallbackNoticeShown { get; set; }

        /// <summary>Video frame rate: 30 (default) or 60.</summary>
        public int VideoFps { get; set; } = 30;

        /// <summary>UI language: "uk", "en", or "" to follow Windows.</summary>
        public string Language { get; set; } = "";

        public string HotkeyText => FormatHotkey(HotkeyModifiers, HotkeyKey);

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Snaphint", "settings.json");


        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = FromJson(File.ReadAllText(FilePath));
                    if (IsValidHotkey(s.HotkeyModifiers, s.HotkeyKey))
                        return s;
                }
            }
            catch
            {
                // Broken file: fall back to defaults.
            }
            return new Settings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, ToJson());
        }

        // Same file and keys as before (enums as names, e.g. "Control, Shift"), so existing settings keep loading.
        [DataContract]
        private sealed class Dto
        {
            [DataMember(EmitDefaultValue = false)] public string? HotkeyModifiers;
            [DataMember(EmitDefaultValue = false)] public string? HotkeyKey;
            [DataMember(EmitDefaultValue = false)] public string? ScreenshotsFolder;
            [DataMember] public bool FallbackNoticeShown;
            [DataMember(EmitDefaultValue = false)] public int VideoFps;
            [DataMember(EmitDefaultValue = false)] public string? Language;
        }

        private string ToJson()
        {
            var dto = new Dto
            {
                HotkeyModifiers = HotkeyModifiers.ToString(),
                HotkeyKey = HotkeyKey.ToString(),
                ScreenshotsFolder = ScreenshotsFolder,
                FallbackNoticeShown = FallbackNoticeShown,
                VideoFps = VideoFps,
                Language = string.IsNullOrEmpty(Language) ? null : Language,
            };
            using var stream = new MemoryStream();
            new DataContractJsonSerializer(typeof(Dto)).WriteObject(stream, dto);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static Settings FromJson(string json)
        {
            var s = new Settings();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            if (new DataContractJsonSerializer(typeof(Dto)).ReadObject(stream) is not Dto d) return s;
            if (Enum.TryParse(d.HotkeyModifiers, out ModifierKeys mods)) s.HotkeyModifiers = mods;
            if (Enum.TryParse(d.HotkeyKey, out Key key)) s.HotkeyKey = key;
            if (d.ScreenshotsFolder != null) s.ScreenshotsFolder = d.ScreenshotsFolder;
            s.FallbackNoticeShown = d.FallbackNoticeShown;
            if (d.VideoFps is 30 or 60) s.VideoFps = d.VideoFps;
            if (d.Language is "uk" or "en") s.Language = d.Language;
            return s;
        }
        public static bool IsModifierKey(Key key) => key is
            Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

        /// <summary>A hotkey needs Ctrl, Alt or Win plus one ordinary key.</summary>
        public static bool IsValidHotkey(ModifierKeys modifiers, Key key) =>
            key != Key.None && !IsModifierKey(key) &&
            (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;

        public static string FormatHotkey(ModifierKeys modifiers, Key key)
        {
            var text = "";
            if (modifiers.HasFlag(ModifierKeys.Control)) text += "Ctrl+";
            if (modifiers.HasFlag(ModifierKeys.Alt)) text += "Alt+";
            if (modifiers.HasFlag(ModifierKeys.Shift)) text += "Shift+";
            if (modifiers.HasFlag(ModifierKeys.Windows)) text += "Win+";
            return text + KeyName(key);
        }

        private static string KeyName(Key key)
        {
            if (key >= Key.D0 && key <= Key.D9) return ((int)(key - Key.D0)).ToString();
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num" + (int)(key - Key.NumPad0);
            return key switch
            {
                Key.None => "",
                Key.Snapshot => "PrintScreen",
                Key.Prior => "PageUp",
                Key.Next => "PageDown",
                Key.Return => "Enter",
                Key.OemTilde => "`",
                Key.OemMinus => "-",
                Key.OemPlus => "=",
                Key.OemComma => ",",
                Key.OemPeriod => ".",
                _ => key.ToString(),
            };
        }
    }
}
