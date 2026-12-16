# Arabic translation review

> **AI translation, needs review by a native speaker.** Every Arabic string in
> `Scarlett/Strings/ar/Resources.resw` was written by an AI model and has not yet been checked by a person.

Thank you for reviewing! You don't need to read any XML. Everything is in **[ar.csv](ar.csv)**, one row per string:

| Column | What it is |
|---|---|
| `key` | The string's name in the code. Don't change it. |
| `english` | The English text. |
| `arabic` | The current Arabic text. |
| `context` | Where it appears (a file or screen name) and notes for translators. |
| `suggestion` | Empty. Write your better Arabic here, and leave it empty where the Arabic is fine. |

GitHub shows the CSV as a searchable table. To edit it, open it in Excel, LibreOffice or Google Sheets (it is UTF-8),
fill in `suggestion` and send the file back, or list the keys and your wording in a comment on the pull request.

## What to keep as it is

- **`{0}`, `{1}`, `{1:0.0}` …** are filled in by the app (a name, a number). Keep each one exactly. You can move it
  anywhere in the sentence.
- **A space at the start or end** of a string (for example `" · {0} GB"`) is there because the text is joined to
  other text. Keep it.
- **Names stay in Latin letters:** Scarlett, Steam, Xbox, Game Pass, Game Bar, Windows, Microsoft Store, Epic, GOG,
  Armoury Crate, Legion Space, Lenovo, ASUS, ROG Ally, Legion Go, AMD, AFMF, RSR, FSR, Lossless Scaling, HidHide,
  SteamGridDB, Discord, LaunchBox, G-Helper, and the like.
- **Controller buttons stay in Latin letters:** A, B, X, Y, LB, RB, LT, RT, LS, RS, M1, M2, Y1–Y3. View and Menu are
  written as words: زر العرض and زر القائمة.
- **Units stay in Latin letters:** W, FPS, Hz, MHz, GHz, GB, MB, °C, ms, %. Time units are Arabic: س (hours),
  د (minutes), ث (seconds).
- **Digits are Western** (0–9).

## Choices made (please say if any of them feel wrong)

| English | Arabic used | Note |
|---|---|---|
| Home / Library / Store / Settings | الرئيسية / المكتبة / المتجر / الإعدادات | |
| Quick Resume | الاستئناف السريع | Translated, like the Arabic Xbox console. Could stay in English. |
| Quick access | الوصول السريع | Scarlett's side menu |
| Command Center | مركز التحكم | |
| Jump back in | تابع اللعب | Home row title |
| Overlay (performance overlay) | التراكب | Could also be طبقة الأداء. |
| Enhanced sleep | السكون المحسّن | |
| Hibernate | الإسبات | |
| Download mode | وضع التنزيل | |
| Desktop controls | تحكم سطح المكتب (label), عناصر تحكم سطح المكتب (in sentences) | the short form fits the Settings list |
| Controller / Gamepad only / Whole controller | وحدة التحكم / ذراع التحكم فقط / وحدة التحكم بالكامل | two reconnect modes that must read differently |
| Button map, Global, In games | تخطيط الأزرار، العام، «في الألعاب» | |
| Game preset | الإعداد المسبق للعبة | |
| Theme / Plugin | سمة / مكوّن إضافي | |
| Tile | مربع | can clash with "square" (RectangleTile / SquareTile) |
| Updates and about | التحديثات والمعلومات | Settings page |
| Starting… / Installing… | جارٍ البدء… / جارٍ التثبيت… | |
| Counts ("{0} games") | الألعاب: {0} or {0} لعبة | so the text is right for any number |
| "3 days ago" style times | منذ {0} يوم | singular after the number; grammatically off for 3–10 |

## Places the translator was unsure about

These are good places to start:

- `RectangleTile`, `SquareTile`: «مربع مستطيل» and «مربع مربّع الشكل» read clumsily.
- `0MinutesAgo`, `0DaysAgo`, `0WeeksAgo` …: "منذ {0} يوم" for every number.
- `0IsBackInYourLibrary`, `OnSaleOn0`: feminine verb, assumes a game (لعبة).
- `DiscordDeafen`, `DiscordDeafenOrUndeafen`: «إيقاف السماع» for deafen.
- `LosslessScaleThisGame` and other Lossless "scale" strings: تحجيم.
- `StickLightingDynamicLighting…`: Windows' "Dynamic Lighting" as «الإضاءة الديناميكية في Windows».
- `LegionPowerLevels…`: Lenovo's mode names (هادئ / متوازن / الأداء / مخصص).
- `BackgroundSlate`, `BackgroundForest` …, and the sleep animation names (Lights out, Breathe, Sundown, Moon): free choices.
- `ActuatesAt`, `LastPlayed2`: joined to other text in the code (a trigger point, a time ago); see how they read
  together in the app.
- `EnhancedSleepSetupMembershipFailed`: the Windows group "Performance Log Users" is left in English.

## How Arabic text sits in the left-to-right layout

Things you will notice on screen, and want to tell us about if they bother you:

- **Each line reads right to left on its own.** Windows looks at a line's first letter: an Arabic letter makes the
  whole line read right to left, a Latin one (a name like Steam) makes it read left to right. That is why sentences
  here start with an Arabic word where possible ("يجهز Steam اللعبة…" rather than "Steam يجهز اللعبة…"). Lines that
  start with a game or friend name the app fills in (`{0}`) can still come out in the wrong order.
- **Digits next to Arabic text are drawn as Arabic-Indic digits** (١٠ لعبة), while numbers on their own stay
  Western (66). Windows does this when it draws the text; the strings themselves hold 0–9. Say if you would rather
  see Western digits everywhere.
- Short labels sit on the left as in English, and icons stay on the left of their labels. A description that
  wraps onto several lines lines up on the right edge of its box, as Arabic text should.

## What this pull request leaves out

- The layout stays **left to right**. Only the text is Arabic. Right-to-left mirroring may come later.
- The Command Center widget in Game Bar and the installer have their own English text and are not translated.
- The website is not translated.
