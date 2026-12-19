# Release notes

Before tagging `vX`, add `release-notes/X.md` (X = `<Version>` in the csproj). The release workflow puts it at the top of the GitHub release notes and fails if it is missing. bazhanka.app shows these sections in its «Оновлення» block.

Format, headings exactly as below:

```
### Що нового
- ...

### What's new
- ...
```

- 2-4 bullets, same meaning in both; Ukrainian is the main text, English its translation.
- Written for the person using the app: what they can do now or what stopped getting in the way.
- One short sentence each, up to 120 characters. No file, class, PR or commit names; no "refactoring", "updated dependencies", "fixed minor bugs".
- Only internal changes: one bullet about what people feel ("Програма швидше запускається"), or «Дрібні виправлення» / «Minor fixes».
- No em dash, only " - ".
