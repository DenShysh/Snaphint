using System;
using System.Globalization;
using System.Windows.Markup;

namespace Snaphint
{
    /// <summary>
    /// UI language. Each string is written in place as a Ukrainian/English pair: Loc.S("Галерея", "Gallery").
    /// By default the language follows Windows: Ukrainian for a Ukrainian Windows, English otherwise;
    /// the tray menu can pin it (Settings.Language).
    /// </summary>
    public static class Loc
    {
        public static bool IsUkrainian { get; private set; } = DetectSystem();

        /// <summary>"uk", "en", or "" to follow Windows.</summary>
        public static void Apply(string setting)
        {
            IsUkrainian = setting switch
            {
                "uk" => true,
                "en" => false,
                _ => DetectSystem(),
            };
        }

        public static bool SystemIsUkrainian => DetectSystem();

        private static bool DetectSystem()
        {
            try
            {
                // Windows display language (not the regional format, which is often Ukrainian on an English Windows).
                return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "uk";
            }
            catch
            {
                return false;
            }
        }

        public static string S(string uk, string en) => IsUkrainian ? uk : en;
    }

    /// <summary>XAML: Text="{local:Tr 'Галерея', 'Gallery'}". Read once when the window is created.</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class TrExtension : MarkupExtension
    {
        public TrExtension(string uk, string en)
        {
            Uk = uk;
            En = en;
        }

        public string Uk { get; set; }
        public string En { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => Loc.S(Uk, En);
    }
}
