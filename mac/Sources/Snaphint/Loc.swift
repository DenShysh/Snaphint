import Foundation

/// UI language. Strings are written in place as a Ukrainian/English pair: Loc.s("Галерея", "Gallery").
/// Chosen in the menu; until then follows macOS: Ukrainian when it comes before English in the preferred languages.
enum Loc {
    private static let key = "Language"

    private(set) static var isUkrainian: Bool = {
        if let chosen = UserDefaults.standard.string(forKey: key) { return chosen == "uk" }
        let codes = Locale.preferredLanguages.map { $0.prefix(2).lowercased() }
        return codes.first { $0 == "uk" || $0 == "en" } == "uk"
    }()

    static func choose(ukrainian: Bool) {
        UserDefaults.standard.set(ukrainian ? "uk" : "en", forKey: key)
        isUkrainian = ukrainian
    }

    static func s(_ uk: String, _ en: String) -> String { isUkrainian ? uk : en }
}
