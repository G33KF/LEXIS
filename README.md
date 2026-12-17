# LEXIS — Mobile Forensics Analysis, powered by the LEAPPs

LEXIS is a mobile forensics analysis platform for Windows, built on **ALEAPP** (Android) and **iLEAPP** (iOS):
from the raw extraction to a complete analysis and a portable, verifiable case.
LEAPP parses the extraction and reports each artifact on its own; LEXIS brings those results
together, so you can search, correlate and tag across artifacts and across devices. Both tools
are bundled in a single portable exe: open an existing LEAPP report, or load a new extraction
and LEXIS runs the right tool for you. No Python, nothing to install.

On top of the LEAPP reports it adds:
- **LEAPP artifacts, organized**: every artifact from the LAVA output, sorted into categories
  and data types (Messages › SMS, Calls › Call Log, ...), by application, or by app and account
  (chats, calls, contacts, media). Tables load as you scroll, with column filters, `/regex/`
  search, inline media and export. Cells holding JSON, XML, plists or protobuf (decoded by
  recognized schema) open as a tree
- **Multi-device cases**: joint timeline and map, co-presence, common contacts, search across devices
- **Statistics over every record**: parties, positions and activity counted on every row of every
  artifact, worked out once in the background and kept with the report
- **Chain of Events (COE)**: the records around a period, a record, a file, a value or a contact,
  in lanes, on one device or several, linked by rules that explain themselves
- **Chats, e-mail, timeline, map, media gallery and documents** in one window, with one search syntax
- **Deleted messages recovered**: the messaging apps' databases carved (WAL and free pages) and
  WhatsApp backups read like the app (their decryption is a [reserved module](#reserved-modules-le));
  recovered rows are marked
- **The extraction file system**: file browser, SQLite reader with WAL and free-page carving, plist reader,
  offline OCR, search inside the files' contents, and a census of every store with what reads it
- **Indicators**: matching of STIX2 indicators and hash sets, root/jailbreak traces, crypto
  addresses and seed phrases, each run kept, and Anomalies (AI) on a run
- **Verifiable exports**: tags and notes, SHA-256 manifests, signed portable cases
- **AI analysis**: off by default. Plug in Ollama, LM Studio or any OpenAI-compatible
  model to analyze, explain, summarize and translate, read images (OCR), transcribe audio and
  analyze videos (frames and audio track on one timeline), with every answer citing the records
  it used. The AI can also read the stores no LEAPP module parses and turn what the examiner
  validates into a new LEAPP module. A built-in MCP server lets any MCP client query the open case

**Supported inputs**
- Existing LEAPP report folders
- File system extractions: unpacked folder, zip (Deflate64 members included, as in KAPE triage zips), tar, tar.gz
- Extractions from major third-party forensic tools (UFD, GK), including advanced logical
  iPhone zips and the encrypted backups some of them keep inside
- iTunes/Finder backups, including encrypted backups from iOS 10.2 and later
- Android adb backups (`.ab`), plain; password-protected ones with an [LE license](#reserved-modules-le)

Evidence is never modified: databases are opened from temporary copies, so the original
files keep their hashes. Tags and notes are saved in `_reader_tags.db` beside the case,
AI results in `_reader_ai.db`.

> [!NOTE]
> *LEXIS is under active development; [CHANGELOG.md](CHANGELOG.md) lists what changed in each version.*
>
> *For details about the logic and architecture, see https://g33kf.github.io/LEXIS/*


## Download

Get `LEXIS-<version>-win-x64.exe` from the [Releases](../../releases) page. The `.sha256` file
beside it is the checksum to verify the download against:

```powershell
Get-FileHash .\LEXIS-2.1.0-win-x64.exe -Algorithm SHA256
```

Windows 10/11 x64 is required. Nothing is installed: the exe runs from any folder. `LEXIS-<version>-win-x64-setup.exe`
installs the same exe for the current user instead, with a Start menu entry and an uninstaller.
`LEXIS-<version>-win-x64.zip` holds the exe, its `.sha256`, the presentation PDF, the release notes and the
CHANGELOG. The WebView2
runtime, which Windows 11 already has, is needed only for the HTML previews and the map.
The interface is in English, Italian, German and French (Settings). Settings > Interface > Theme
chooses Classic, or Modern in light or dark; the theme applies at the next start. Settings > Interface >
Text size and Icon size (100-200 %) enlarge the whole interface at once, menus and tooltips included,
drawn as vectors with no loss of sharpness.

### Reserved modules (LE)

There is one LEXIS for everyone: there is no separate LE edition. The modules that decrypt an application's protected
store are **not published**, neither as source nor sealed: each LE license carries them, encrypted with a key of its
own and marked with its holder, so a key or a module that leaks names the license it came from. Decrypting such stores can
fall under anti-circumvention rules (Tencent, for example, has asked GitHub to remove tools that decrypt WeChat
databases under 17 U.S.C. § 1201, and ALEAPP removed its own WeChat module on 2026-11-26), so they are opened only by
an LE license, given to examiners who work lawfully on the data:

| Code | What it decrypts |
| --- | --- |
| `WCdec_LE` | WeChat for Android: an encrypted `EnMicroMsg.db` |
| `WAdec_LE` | WhatsApp and WhatsApp Business local backups (`crypt12`, `crypt14`, `crypt15`), with the key files of the extraction |
| `ABdec_LE` | Android adb backups (`.ab`) protected by a password |
| `KSdec_LE` | AndroidX EncryptedSharedPreferences, with a keystore export supplied by the examiner |
| `LVdec_LE` | LOCKED Secret Calculator Vault: media and index |
| `PVdec_LE` | Secret Calculator Photo Vault: media, with a known PIN |
| `VUdec_LE` | The reader's Photo Vault unlock: right-click the vault inventory › *Vault*, PIN search (dictionary, numeric) and media decryption; the results go to the LEXIS sidecar, never into the LEAPP report |

Without a license everything else works: the plain stores are read (WeChat Moments, the account files, an
`EnMicroMsg.db` decrypted before the extraction, plain `.ab` backups, WeChat for iOS), each reserved artifact lists its
data with a "reserved module" note, nothing is decrypted, and the processing log names each module that needs a
license. An **LE license** is a personal `.lexislicense` file, installed from *Tools › LE plugins*, which lists each
reserved module as unlocked, locked, expired or for another key; it is free and given, after a check, to law enforcement,
the judiciary and its experts, forensic work with legal standing and forensic research
([LICENSEE.md](LICENSE.md)). **License requests: [info@gk-forensics.com](mailto:info@gk-forensics.com),
[gk-forensics.com](https://gk-forensics.com).**

## What the reader adds on top of LEAPP

### Cases and devices
- **Investigation case** (`.lexiscase`): several devices opened together, with a name, a proceeding
  number, and a label and colour per device. Devices can be renamed, reordered, moved between
  cases or removed. Reports opened on their own join a default case.
- **Case Summary** per device, in tabs (Overview, Device, SIM cards, Owner & accounts, Users,
  Report): the device, every SIM card recorded with its first and last date, wipes and setups,
  Android users and profiles, the extraction, the user contents by kind, the artifacts that
  failed with their error, and whether LEXIS or ALEAPP/iLEAPP made the report. The **Owner** tab
  lists each name, number, address and account that identifies the user.
- **Accounts Overview**: one row per account of each app or service, merged from the artifacts
  that record it; every value names the artifact and column it came from.
- **Case tree** with artifacts grouped by category, or by application in a parallel view. Tables
  load while you scroll and have column menus, `/regex/` filters, and CSV/JSON export.
- **Communications by application and account**: one node per app, then its accounts, each with
  its chats (private, group, channel, status; deleted and recovered), calls, contacts, media and
  other data. An account whose number was not found says why. WhatsApp local backups have their
  own node, one per backup.
- **Data by application**: every app by package or bundle ID, grouped by its origin (installed by
  the user, preinstalled, system, traces only), with a summary of installation, usage, storage,
  permissions and traffic, every value with its source, then its user and technical data and the
  media in its folders, and an *Extraction Files* node over only that app's folders.

### Reading the data
- **Chats** with message bubbles, replies quoted and linked, reactions, edits and deletions,
  inline media, shared positions, participants matched to their contact record, chat pictures,
  and search inside a chat. Private and group chats are told apart, and chats are split by the
  user's account, SIM card or backup. Recovered (deleted) messages are marked with how they
  were recovered, and WeChat voice messages (SILK) play. Each chat exports to a paged HTML
  report in a WhatsApp or Telegram look.
- **E-mail**: the mail tables of every app (Gmail, K-9, FairEmail, Proton…) in one list and per
  app and account, with sender, recipients, folder, attachments and body; an HTML body is shown
  without scripts or network.
- **Timeline** built from every datetime column, filtered by period and by artifact.
- **Map** (Leaflet, inside LEXIS) of every row that has coordinates, filtered by stated accuracy if
  wanted, with the route, pictures
  taken at a place, and zones of interest with visits and first and last time. Maps work
  offline from downloaded countries or areas. A record with a start and an end is drawn as a
  journey; its estimated way along the roads is computed on this computer, and labelled as an
  estimate, not the way travelled. **Get address** names a position offline first, online only
  after a Yes.
- **Media gallery** of the extraction's media, with every chat message each file was sent or
  received in (copies with the same bytes included), EXIF data, filters by app, direction and
  date, and colour tags; each app has its own gallery. A **media viewer** zooms pictures, plays
  video and audio, and shows PDFs in a sandboxed viewer.
- **Documents**: every PDF, Office, OpenDocument, RTF and iWork file of the extraction in one
  list, typed from its first bytes, with the artifacts that read it; PDFs show their first page.
- **Statistics**: user activity by weekday and hour, busiest days, top parties, contacts, apps and places.
- **Details** pane, in tabs: a resizable preview, every embedded metadata of a media file, the
  record's source on the device with the file's times, and any number decoded as a date under
  11 common timestamp epochs; then the text read from the file and the AI analyses of the item.
- **Search**: one syntax for search, filters, timeline and chats (`a b`, `a | b`, `-a`, an exact
  phrase, `/regex/`), per device or across devices, with a removable history of searches.
  Results come as a table, filterable by any column. Search also reads the text inside the
  extraction's files (PDF, Office, every row of every SQLite table, plists, text) and the AI results, and
  names every file it could not read in full; keyword lists can be loaded from a file, in any language.

### Chain of Events (COE)
- The records around an anchor (a period, a typed day and time, a record, a file, a value, a
  number or account, one or more subjects, an app, a place) in four lanes, on one device or on
  several devices of a case.
- Events are linked by fixed rules, each explaining itself: a message sent on one phone and
  received on the other within the clock tolerance, a recovered text cut short paired with the
  whole one, the first communication with a contact the devices share (stated as not proof).
- Every communication names its app, also when its account or party is not identified. Copies
  of one message or call are one event. Country indications (a call log's country code, an
  operator's roaming SMS, a network's mobile country code) are shown as the network's country,
  not the user's place. Bulk statistics are grouped so they do not hide the user's actions.
- A COE on a file follows its names, the files with the same content on every device and each
  device's references to them; a COE on an element searches it in every artifact of every device.
- A COE is kept as built: it reopens with the events it collected, and says when the report changed
  since, with *Rebuild* (a new version, never automatic). *Delete* removes a COE with its versions, saved events and
  AI answers.
- Optional AI: *Explain* (the account under fixed headings), *Review* (the events that matter and those that do
  not, each line cited) and *Ask* (Answer, Evidence, Limits, each with its sources), with reorganization proposals
  applied only when the examiner approves them. A COE too large for one request is read in time slices, then
  summed up (*Quick*, the default, *Thorough* or *Continuous*); a COE of several devices keeps each device's events
  apart. The same job on the same events, in the same mode and to the same model, opens its saved answer, with *Run
  again*; the time a request will take is estimated from the model's last answers. Times the answer copies from the
  events or the question are not flagged as wrong. Every change is a new version; versions can be compared. A **Story** view shows the people, the steps and their
  technical support.
- Exports to HTML and PNG with SHA-256.

### Across devices
- **Joint timeline** and **joint map** of the chosen devices.
- **Co-presence**: places and times where two or more devices were together.
- **Common contacts**: numbers and accounts shared by the devices, from contacts, calls and
  messages, matched with or without the country code.
- **Chain of Events** over several devices of a case (above).

### The extraction itself
- **Extraction Files**: a file browser by device path. File types are identified by their magic
  bytes. Archives can be browsed inside, nested ones too. JSON, XML and HTML are shown formatted,
  and the view has hex, text and thumbnails. You can search file contents and see which files
  the artifacts read. Files can be **tagged**.
- **Census of every store**: when a case opens and at the end of every processing, each store of
  the extraction (database, plist, XML, JSON, LevelDB…) is listed as parsed by a module, read by
  a module without records, or not read by any module. The device overview gives the census in one line,
  with a link to *Unparsed data analysis*.
- **SQLite reader**: any SQLite file opens from a temporary copy with its `-wal`, `-shm` and
  `-journal` files. It shows tables, views, indexes and schema, plus records carved from the
  WAL and from free pages, and saved queries offered when their tables exist.
- **Plist reader**: XML and binary plists as a tree, and NSKeyedArchiver archives resolved into
  their objects.
- **OCR, offline**: pictures and scanned PDFs read with Tesseract (carried by LEXIS) or the OCR
  built into Windows. The text goes to the search.
- **Content manifest**: a SHA-256 of every file and one root hash over the whole extraction.
  The root hash is the same for a folder and for its zip.
- **File times and hashes**: the times the extraction records for every file the modules read
  are kept in the report; hashing those files is a choice (MD5, SHA-1 or SHA-256).
- **Export of a data source**: verified copies of an artifact's source files, with
  `SHA256SUMS.txt` and `PROVENANCE.txt`.
- **Photo Vault unlock** (reserved module `VUdec_LE`, LE license): right-click the Secret Calculator Photo Vault
  inventory › *Vault* for the PIN search (dictionary, numeric) and the media decryption; the results go to the LEXIS
  sidecar beside the case, never into the LEAPP report. Without a license the action is not offered.
- The acquisition file beside an extraction (`.ufd`) is read for its device, extraction and
  hash details.

### Indicators (IOC)
- STIX2 indicator files and MD5/SHA-1/SHA-256 hash sets, matched against every text cell and
  against the extraction's file list. Patterns not understood are counted and declared.
- Root and jailbreak traces, including current tools (Magisk modules, KernelSU, APatch, LSPosed,
  Dopamine, checkra1n…). Weakened security settings (unlocked bootloader, verified boot state,
  debuggable builds, user certificate authorities, configuration profiles), the age of the
  security patch, privileged app roles, device admins, a global proxy, apps installed from
  outside a store.
- Cryptocurrency addresses and BIP-39 seed phrases, reported only when their checksum holds.
  Address types: Bitcoin (segwit checked by witness version), Litecoin, Dogecoin, Tron, Ethereum
  (EIP-55) and Monero. Wallets by package, bundle ID, browser extension and wallet file.
- Tagging by keyword or regex rules.
- Every run is kept with its time, the LEXIS version and its inputs' SHA-256, never changed; one row per
  function, and "Run shown" shows an earlier run again.
- Anomalies (AI): what stands out in a run, each point with its record, column and value; a point citing no
  record is marked NO SOURCE, one quoting a value its record does not hold VALUE NOT FOUND.

### Tags, notes and exports
- **Tags and notes** on records, chats, media and extraction files, with colours and keyboard
  shortcuts. **Tagged Items** lists them all, with actions on several rows at once.
- **Analysis state**: tags and notes exported and imported, carried to a new parsing by hash.
- **Exports log**: every export of the session, with its time, its source device and where it
  went. The log can be saved as CSV.
- **Portable case**: a zip with the case and the reader beside it. It can carry:
  - the source files of the included artifacts, or every file the parsing read;
  - the tagged extraction files.
  Every file is checked by SHA-256 against the copies LEAPP made. `SHA256SUMS.txt` is signed
  with the examiner's ECDSA P-256 key, which is kept in the Windows key store. **Verify
  package** checks a received portable case.

### AI (optional, local first)
- Off until a model server is configured. **Ollama** and **LM Studio** are the defaults; any
  OpenAI-compatible endpoint can be added, with API keys protected by DPAPI (a remote server
  only over https). The **Claude CLI** can also act as the model server.
- On checked records, chats or media: summarize, translate, explain, describe images with OCR,
  and run a complete analysis of chosen data categories against an objective. Each answer cites
  the records it used. A request too large for the model is sent in parts sized from the context
  it has loaded; no answer is left half.
- **Explain** on a record explains what it is and each value it holds.
- **Video analysis**: frames taken every N % of the duration or every N seconds, described by
  the vision model, and the audio track transcribed, on one timeline, with the SHA-256 of each
  frame sent.
- **Pseudonymization** of what leaves for each server, the Claude CLI and MCP; pictures, frames
  and voices are named and confirmed first. Translations are kept with the records; a result
  exports as HTML, Word or PDF with numbered sources.
- The examiner can correct or exclude any AI analysis; the model's text is kept, nothing is deleted.
- **Unparsed data analysis, by app**: the apps of the census with their stores no module reads.
  The AI writes a recipe for each store (what the app and the store are, a category for each
  table, the decoder of each blob column) and proposes joins between the app's tables; LEXIS
  checks every name against the schema, measures each join on every row and applies only those
  at or above the examiner's threshold, with **Validate** and **Reject**. On a store a module
  already parses, **Deepen with AI** asks only for what the module leaves out.
- **An AI view of an app already read**: from *Data by application*, the app's own artifacts go
  to the AI as the facts of their columns; LEXIS checks the proposed view, reads every row and
  shows it under *AI Analysis*, each row tied to the report row it came from. One AI analysis runs
  at a time: **Stop** in the status bar ends it, and what it had already saved stays in the case.
  An app larger than the model's context goes over several requests, never cut.
- **Check if AI Generated** (images): right-click pictures in the gallery, an artifact's thumbnails or a chat. LEXIS reads the file's own indicators, with no model: C2PA content credentials, the IPTC digital source type, generation parameters in PNG text, a generator or an AI editing app named in EXIF or XMP, the edit history, dates and sizes. Two grades, generated and edited, from none to very high, never a percentage. With AI on, a vision model gives a second opinion on the image and its indicators, one step at most. A badge on the tile shows the result and Details lists every indicator; a HEIC shown as JPEG is checked on its device file. Review aid, not a finding.
- **A LEAPP module from the validated recipes**: LEXIS writes the ALEAPP or iLEAPP module of an
  app's SQLite stores and its test, runs it with LEAPP on the same extraction, compares every row
  with what LEXIS reads, and installs it only when every row is the same. **Import module…**
  checks a module's imports and loads it alone before installing it.
- Audio transcription with **whisper.cpp** on this machine, set up from the AI settings (each
  file kept only if its SHA-256 is the published one). Opus, AMR, M4A and MP3 are converted by
  the ffmpeg carried by LEXIS.
- **MCP server** inside the open LEXIS: LM Studio, Claude Desktop or any MCP client can read
  the open case through it, chats included.

## Modules added to ALEAPP and iLEAPP

The two tools are vendored in `ALEAPP/` and `ILEAPP/`:

| Vendored copy | Upstream source | Base |
| --- | --- | --- |
| `ALEAPP/` | [abrignoni/ALEAPP](https://github.com/abrignoni/ALEAPP) | commit `f8912f91` (2026-12-16) |
| `ILEAPP/` | [abrignoni/iLEAPP](https://github.com/abrignoni/iLEAPP) | commit `d7993962` (2026-12-16) |

The public code stays untouched. The LEXIS modules live in `scripts/lexis_artifacts/` and load
after the tool's own artifacts:
- a LEXIS artifact with the key of a public one replaces it; if it fails, the public one runs
  instead, so nothing is reported twice and LEXIS never gives less than LEAPP;
- an extension loads the live public module, applies its `patches/<name>.diff` in memory and
  publishes the result under the same keys; if the diff no longer applies, the public module
  runs and the report says so. Upstream's columns keep upstream's values, the LEXIS readings
  are added columns, and an extension never gives fewer rows than the public module;
- a LEXIS module whose data upstream now reads in full is retired, and the public module runs;
- the few changes to the tools' core files are kept as one diff per file in `lexis_patches/`,
  applied to each new upstream copy and never forced.

Each module's `notes` field says what was validated on real data and what was checked only on
synthetic files. The LEXIS modules, extensions included, are under the LEXIS License ([LICENSE.md](LICENSE.md)); the
ALEAPP and iLEAPP modules, and the parts of their code a LEXIS module reproduces, keep the license of their official
repositories (today MIT, see [NOTICE](NOTICE)). The modules marked *reserved* below decrypt only with an LE license.

### ALEAPP

| Module | Artifacts |
| --- | --- |
| `LEXIS_WhatsApp.py` (replaces `WhatsApp.py`, `whatsAppBusiness.py` and `whatsAppExtended.py`, with `patches/WhatsApp.diff`) | WhatsApp and WhatsApp Business, per app and per Android user, with Account ID and App · Messages with replies, reactions and system events · Contacts · Call Logs · Group Details · Channels · Contact Cards · View Once Media · LID Map · WhatsApp Backups (`msgstore*.db.crypt12/14/15`, decrypted with the key files in the extraction by the reserved module `WAdec_LE`; without an LE license listed as not decrypted), each read by every artifact of `msgstore.db` · Account Identification · Profile Photos · Recovered Chats · Unattributed Carved Records |
| `LEXIS_Carved.py`, `sqlite_carver.py`, `lexis_carving.py` | Deleted records of the messaging apps carved from SQLite (page versions, WAL, free space), in the same tables and chats with recovery columns · `<App> - Unattributed Carved Records` |
| `LEXIS_WeChatMultiAccount.py`, `base/weChat.py` (removed upstream, kept whole; decrypting `EnMicroMsg.db` is the reserved module `WCdec_LE`, see [Reserved modules](#reserved-modules-le)) | WeChat - Messages · Contacts · Conversations · Account · Calls · Transfers and Red Envelopes · Shared Locations · Moments · Moments Likes and Comments · Group Members; every account on the device, Account ID/Name per message · Recovered Chats · Unattributed Carved Records |
| `LEXIS_Signal.py` (extends `signalAndroid.py`) | Signal - Messages adds Record Status, Edited At and Edit History · Messages, Calls, Groups, Contacts and Attachments add the people named in Signal's own order (contact name first), Contacts a Profile Name · Message Edits · Stories |
| `LEXIS_Session.py` (extends `sessionMessages.py`) | Session - Messages adds Source File |
| `LEXIS_Threema.py` (extends `Threema.py`) | Threema - Messages adds Modified · Contacts adds ID State · Groups and Distribution Lists · Distribution List Messages |
| `base/FacebookMessenger.py` (read by `LEXIS_Carved.py`) | Facebook Messenger - Chats adds Chat Type |
| `patches/instagram.diff` (extends `instagram.py`, read by `LEXIS_Carved.py`), `LEXIS_InstagramThreadsApp.py` | Instagram - Direct Messages adds Account ID, Chat Type, Context, the JSON text where the text column is empty, and the shared title, text, link and preview; the public artifacts also read Threads from Instagram · Threads from Instagram - Account |
| `LEXIS_SmsViews.py`, `wrapped/recoveredSms.py`, `recoveredCalls.py`, `lexis_sms_sim.py`, `LEXIS_SimInfo.py` (extends `siminfo.py`), `LEXIS_SmsMmsBackup.py` (extends `smsmmsBackup.py`) | SMS Messages and Call Logs - Recovered Records, the SMS ones also as chats · SMS and MMS per SIM card · siminfo: MCC and MNC from the older integer columns · SMS and MMS Backup: also a backup file under a folder named mirror (a Magisk mirror) when it is the only copy |
| `LEXIS_AirtagAndroid.py` (extends `airtagAndroid.py`) | Android Airtag Scans: Scan records carved from the write-ahead log |
| `LEXIS_RecoveryApps.py` (extends `recoveryApps.py`) | Recovery Apps - Captured Messages: also eighteen "recover deleted messages" and notification-log apps with no published schema, read by a heuristic and marked so |
| `LEXIS_AccountsCe.py` (extends `accounts_ce.py`), `LEXIS_Wellbeing.py` (extends `wellbeing.py`) | Account Extras: an extras table lacking a column is read, not failed · Digital Wellbeing - App Settings: every package of `app_config`, also those with no timer, warning or suspension |
| `LEXIS_ChatGPT.py` (extends `chatgpt.py`), `LEXIS_ChatGPT2.py` (extends `chatgpt2.py`) | ChatGPT - Cached Media: also PDF and office documents, audio and video · ChatGPT - Conversations: messages no chunk holds, the earlier layout, conversations with no stored message, Attachments and Attachment Names |
| `LEXIS_ChromeShortcuts.py` (extends `chromeShortcuts.py`), `LEXIS_chromeAccounts.py` (extends `chromeAccounts.py`), `LEXIS_HeyTapBrowser.py` (extends `androidBrowser.py`) | Chromium - Omnibox Shortcuts and Chrome Accounts: also Samsung Internet, Opera and Android System WebView · Android Browser - History, Bookmarks and Search Terms add the history type, the iflow source and the bookmark parent, deleted records carved · HeyTap Browser - Quick Search History |
| `LEXIS_Gmail.py` (extends `gmailEmails.py`), `LEXIS_HonorEmail.py` (extends `androidEmail.py`), `LEXIS_GoogleMapsGmm.py` (extends `googleMapsGmm.py`), `LEXIS_FirebaseInstallations.py` (extends `firebaseInstallations.py`) | Gmail - App Emails adds Folder, Read, every To, Field 3 Addresses and Source File · Android Email - Messages adds Server Timestamp, Snippet and Attachment Details, deleted records carved · HONOR Email - Accounts (whether a password is stored, never its value) · Google Maps Directions adds Via, Copies, Row IDs, URL Reading and Source File · Firebase Installations adds Auth Token, Refresh Token and Source File |
| `LEXIS_AllTrails.py` (extends `allTrails.py`), `LEXIS_Skout.py`, `LEXIS_TextNow.py` (extends `textnow.py`) | AllTrails: the public artifacts also on layouts that lack some columns, per Android user, deleted records carved · Map and Track Points · Reviews · Saved Lists · Lifeline Safety Sharing · Lifeline Messages · Log Location Fixes · App Sessions · Preferences · Skout Messages and Users: deleted records carved · Text Now - Call Logs, Messages, Contacts and Conversation Files: stored columns added, deleted records carved · Conversations · Group Members · Blocked Contacts · Caller ID |
| `LEXIS_SkypeS4l.py`, `LEXIS_Venmo.py` (extends `venmo.py`), `LEXIS_CoverMe.py` (extends `coverMe.py`), `LEXIS_PrivateSmsBox.py` (extends `privateSmsBox.py`) | Skype s4l store (account, messages, call log, conversations, address book, profiles) · Venmo: stored columns and Source File added, deleted records carved · Transaction Searches · CoverMe: the public artifacts with stored columns and Source File, deleted records carved · Vault Logins, Failed Vault Logins, Vault Passwords, Account and Protection Settings, Protection Preferences, Secretary Notices · Private SMS Box - Messages, Call Log and Contacts add Source File, deleted records carved |
| `LEXIS_CalculatorPlusVault.py` (extends `calculatorPlusVault.py`), `LEXIS_LockedSecretCalculatorVault.py`, `LEXIS_SecretCalculatorPhotoVault.py` (extends `secretCalculatorPhotoVault.py`) | Calculator+ - Hidden Photos and Vault PIN add the decrypted copies, the vault folder and the PIN file of older builds · Hidden Videos · Locked Secret Calculator Vault - Hidden Media and Index Tables (reserved module `LVdec_LE`) · Secret Calculator Photo Vault - File Inventory adds the vault columns · Vault Key · Unlock (on demand) (reserved modules `PVdec_LE` and, in the reader, `VUdec_LE`); without an LE license listed with a "reserved module" note |
| `LEXIS_ColorOSCalculator.py` (extends `googleCalculator.py`), `LEXIS_ColorOSFileManager.py` (extends `colorOSFileManager.py`), `LEXIS_ColorOSGallery.py` (extends `colorOSGallery.py`), `LEXIS_OplusDocumentsReader.py` (extends `oplusDocumentsReader.py`) | Calculator - History adds Stored Bytes, also the ColorOS calculator · ColorOS File Manager, ColorOS Gallery and OPPO Documents: Source File added, deleted records carved · File Manager - Privacy Collection Log · Gallery - Search History · OPPO Documents - Recycle Bin |
| `LEXIS_HonorLogServiceEvents.py`, `LEXIS_HonorMediaLibrary.py` (extends `honorMediaLibrary.py`), `LEXIS_HonorVideoEditor.py` | HONOR - HiView Events and Event Summary · Media Library (Gallery) adds Delete Package, Delete App Name and Row ID, deleted records carved · Gallery Photo Interactions adds Row ID · Video Editor Projects |
| `LEXIS_GoogleWalletTapAndPay.py` (extends `googleWalletTapAndPay.py`) | Google Wallet (payment methods, cards, transactions and taps, stored value, smart taps, passes) adds Source File, deleted records carved |
| `LEXIS_BluetoothStores.py`, `LEXIS_bluetoothGatt.py` (extends `bluetoothGatt.py`), `LEXIS_QcrilRadio.py` (extends `qcrilRadio.py`), `LEXIS_NetworkPolicy.py` (extends `networkPolicy.py`), `LEXIS_WifiSupplicant.py` (extends `wifiSupplicant.py`) | Bluetooth Config Backup - Devices · Bluetooth GATT Cache - Attributes · Qualcomm RIL - MBN ICCID and IMSI Exceptions, Operator Types and Properties · Network Policy - Whitelist Entries and Subscription Plans, the public ones with more fields · Wi-Fi Direct - Device Identity with every global setting · Wi-Fi Supplicant - Networks |
| `LEXIS_Keystore2.py`, `android_keystore.py`, `encryptedSharedPreferences.py`, `LEXIS_Magisk.py` (extends `magiskDaemon.py`), `LEXIS_DeviceAdmins.py` (extends `deviceAdmins.py`) | Keystore Key Entries and Keystore Legacy Store with deleted records carved (no key material read) · Encrypted Shared Preferences, decrypted with the keys of a keystore export supplied by the examiner (reserved module `KSdec_LE`) · Magisk: Source File on every artifact, `magisk.db`'s deleted records carved · Device Administrators: also the device owner and profile owners |
| `android_backup.py`, `androidBackupApps.py`, `LEXIS_BackupManager.py` (extends `backupManager.py`) | `-t ab` input: adb backups read following the AOSP format, the password-protected ones with the reserved module `ABdec_LE` · Android Backup - Apps · Backup Manager |
| `LEXIS_BootBuildRecords.py`, `LEXIS_DeviceUsageLogcat.py`, `LEXIS_PackageManagerLogs.py`, `LEXIS_PackageUsageLists.py`, `LEXIS_PreRebootDumps.py`, `LEXIS_ProcessExitInfo.py`, `LEXIS_SyncStatus.py`, `LEXIS_UpdateEngine.py` (each but the first extends the public module) | Boot Build Records - Last Header · Device Usage: also the logs of bug reports · Package Manager logs · Package usage, Dynamic Code Loading and disk stats · Pre-Reboot Dump - Files, Install Sessions and Rollbacks · Process Exit Info - Unknown Fields · Sync Statistics - Days · Update Engine |
| `LEXIS_AppOpsHistoryXml.py` (extends `appOpsHistoryXml.py`), `LEXIS_PersistentProp.py` (extends `persistentProp.py`) | App Ops History (history XML): the Android 10 layout and its op names · Persistent Properties: a store larger than the 16 MiB read is named in the run log |
| `LEXIS_WePlanSdk.py`, `LEXIS_SamsungSecureWifi.py`, `LEXIS_SamsungFindMyMobileScans.py` | WePlan SDK - Locations and Cells · WePlan SDK - Wi-Fi Networks Scanned · Samsung Secure Wi-Fi - System Events · Samsung Find My Mobile - Scanned devices |

### iLEAPP

| Module | Artifacts |
| --- | --- |
| `LEXIS_WhatsApp.py` (extended) | WhatsApp and WhatsApp Business, read per app group container, each with the account's own JID and name · Messages with replies, reactions, call results and system events · Call History · Contacts · Message Reactions, Channel Reaction Tallies, Group Events and Group Membership Changes · Account Identification · Profile Photos · Recovered Chats · Unattributed Carved Records · Search Index Entries Not In ChatStorage · Recently Searched Chats · Message Parent Links · Business Profiles |
| `LEXIS_WeChat.py` (extended), `sqlite_carver.py` | WeChat - Messages adds Source File, the conversation view and the carved deleted rows with their edit history · Media Files: the file of such a row named Deleted · Moments adds Source File · Recovered Messages (older page versions, free space, search index) |
| `LEXIS_Carved.py` (extended), `lexis_carving.py`, `base/sms.py` | Deleted records carved from SQLite for Telegram, SMS & iMessage, TikTok, Facebook Messenger, Google Chat and Voice, Proton Mail, Microsoft Teams and other messaging apps, in the same tables and chats · `<App> - Unattributed Carved Records` · SMS & iMessage - Recovered Chats · Telegram Messages with the account's user ID, name, username and phone, Chat Type, and the preview the message stores when its media is not in the extraction · SMS with Chat Type |
| `LEXIS_Keychain.py` (extended) | Keychain Record Metadata adds Label, Description and Data |
| `LEXIS_ChatGPT.py` (extended) | ChatGPT - Conversations Metadata: the conversation view groups the files of one Conversation ID |
| `LEXIS_MapsSync.py` (extended), `LEXIS_CalendarAll.py` (extended) | Maps Sync adds Journey Position Not Valid · Calendar Events: invitees and sharing participants also from stores that lack some columns |
| `LEXIS_IosDiagnosticReports.py` (extended) | iOS Diagnostic Reports - OS Versions (`.ips` and Analytics-Journal metadata) |
| `LEXIS_WebkitResourceLoadStatistics.py` (extended) | WebKit Resource Load Statistics: a plist that does not parse no longer stops the artifact |
| `LEXIS_FindMySearchpartyd.py` (extended) | Find My - Beacon Names and Safe Locations: searchpartyd's keys also looked up in the keychain the Keychain artifacts read, Source File added |
| `LEXIS_GoogleAppSearchHistory.py` (extended), `LEXIS_GlobalPreferences.py` (extended) | Google App - Search and Web History and Global Preferences add Source File |
| `LEXIS_ApplePush.py` (extended), `LEXIS_ApplePushChannels.py`, `LEXIS_IdentityServices.py` (extended), `LEXIS_KeyTransparency.py` (extended), `LEXIS_StatusKit.py` (extended) | Apple Push, Identity Services, Key Transparency and StatusKit add Source File · Apple Push Channels |
| `LEXIS_DeviceName.py` (extended), `LEXIS_DeviceLifecycle.py` (extended), `LEXIS_NsurlsessiondTasks.py` (extended) | Device Name and Lockdown Data Ark: also the bookkeeping keys, with Time and Source File · Mobile Software Update and Restore Dates adds Source File · Background URL Session Tasks adds Current Request URL |
| `LEXIS_AppContainers.py`, `LEXIS_CoreFollowUp.py` (extended), `LEXIS_SharedAlbums.py` (extended), `LEXIS_AppleWeather.py` (extended), `LEXIS_HealthOtherSamples.py` | Bundle ID by App Container · System Follow-Ups and iCloud Shared Albums add Source File · Weather - Last Fetch by Coordinate also from a lastFetch table without latitude and longitude columns · Health - Other Samples |
| `LEXIS_FileSystemEvents.py` (extended), `LEXIS_WazeVoiceFiles.py` | FSEvents: the shared cache closed after reading, so it can be deleted · Waze - Cached Voice Prompts (VoiceFilesDataModel) |

Core changes (`lexis_patches/`, one diff per file): the LEXIS module folder in the plugin loader,
where a module that fails to import is skipped and an extension that does not apply is named in
the run log; `--hash md5|sha1|sha256` of the files the modules read; zip names stored in UTF-8
without the UTF-8 flag read as UTF-8; console output in UTF-8; `-t ab` input and a supplied
`--keystore` export (ALEAPP); the encrypted iTunes backup
password taken from an environment variable or a file and never written to the log or the report,
and a `-wal`, `-shm` or `-journal` beside a backup's database listed apart, so SQLite does not
apply the live file system's copy to it (iLEAPP).

Not supported: encrypted legacy iTunes backups (`Manifest.mbdb`, iOS before 10.2).

## Build

You need the .NET 10 SDK and Python 3.10+. Each LEAPP needs its own virtual environment,
`python -m venv .venv`, created inside `ALEAPP\` and inside `ILEAPP\`.

```powershell
.\build.ps1              # PyInstaller builds of ALEAPP and iLEAPP, then the reader with both embedded
.\build.ps1 -SkipLeapp   # reuse the last LEAPP builds
dotnet test              # Core tests
```

The output is `release\LEXIS-<version>-win-x64.exe` plus its `.sha256`. The version comes
from `<Version>` in `src/AleappReader.App/AleappReader.App.csproj`. Release files are
published on GitHub Releases and are never committed.

## Layout

```
src/AleappReader.Core/        case reading, search, indicators, manifest, COE (no UI)
src/AleappReader.App/         WPF app (MVVM)
tests/AleappReader.Core.Tests/
ALEAPP/  ILEAPP/              vendored LEAPP tools with the modules above
tools/                        LEAPP sync and patches, ffmpeg and SILK builds, maps, translations
build.ps1                     builds the release
release/                      build output (ignored by git)
```

## Credits and Contributors

LEXIS is built on the **LEAPP project by Alexis Brignoni and its contributors** (MIT):
- [ALEAPP](https://github.com/abrignoni/ALEAPP)
- [iLEAPP](https://github.com/abrignoni/iLEAPP)

- **Alessio Ferrara** ([@Medvjed80](https://github.com/Medvjed80)), contributor, with [his fork of LEXIS](https://github.com/Medvjed80/LEXIS). The support for
  advanced logical iOS zips (`UfedLogical`, with the backup password read from the acquisition file) and the analysis state
  export and import (`AnalysisState`, tags and notes carried to a new parsing by hash) come from his code. Also thanks from ideas exposed and used to fix features and code and improve features.
 
Thanks to everyone who helped!

# Suggested open-source forensic tools

Open-source tools that work well next to LEXIS, mainly in the acquisition phase.

## iCloudKit Extractor

**[iCloudKit Extractor](https://github.com/GiordanoSconti/iCloudKitExtractor)** — by Giordano Sconti (Forensis-Lab) — MIT.

A WPF forensic lab tool for Apple ID sign-in, Escrow/PCS unlock, device backup download and
CloudKit data export, built on undocumented Apple protocols. **Suggested for iCloud data:**
it completes stable, full downloads of personal iCloud backups even when iCloud.com is off,
Advanced Data Protection is enabled, or Lockdown Mode is on — cases where commercial
extractors often fail. It exports iCloud Keychain material (passwords, notes and OTP,
Wi-Fi, certificates, keys, passkeys) and CloudKit data. The backup it downloads arrives in
iTunes/Finder layout and can be opened directly in LEXIS for the full analysis.
Research/lab software: undocumented Apple APIs and account-ban risk — use only with your
own Apple ID, and at your own risk.

## UFADE

**[UFADE](https://github.com/prosch88/UFADE)** — Universal Forensic Apple Device Extractor — by C. Peter ([@prosch88](https://github.com/prosch88)).

A Python tool (built on pymobiledevice3 and iOSbackup) that automates the acquisition from
Apple devices (iPhone, iPad): device information and installed-apps list, logical
iTunes-style backups (with optional bruteforce of an unknown backup password), decrypted
Logical+ backups, UFED-style ZIP exports loadable in Cellebrite Physical Analyzer, PRFS
backups, full filesystem backups from jailbroken devices, and Apple Unified Log collection.
Finalist of the SANS Difference Makers Award 2024 ("Innovation of the Year — Open-Source
or Product Tool"). Requires Python ≥ 3.11; Windows builds are published on the releases page.

## Avilla Forensics

**[Avilla Forensics](https://github.com/AvillaDaniel/AvillaForensics)** — by Daniel Avilla (São Paulo State Police officer).

A free mobile forensic tool for Android (ADB), written in C# for Windows 10/11: logical data
extraction, backup conversion to formats compatible with IPED and Cellebrite Physical
Analyzer, the APK Downgrade module for 400+ apps (WhatsApp, Telegram, Messenger, Instagram
and others) without root, full extraction of app data from the DATA partition (including
secondary profiles), simultaneous acquisition from multiple devices, and AES-256 encrypted
integrity logs with HMAC signatures (.avilla files). Winner of the Forensics 4:Cast award
for the best non-commercial tool. GPL-licensed.

---

Suggested because they complement LEXIS in the acquisition phase and also are OpenSource: LEXIS remains the analysis
layer for the material they collect.


### Other projects

These projects were studied for features. Code was ported only where the license allows, with attribution. The other features were
reimplemented from the idea only.

| Project | License | What it contributed |
| --- | --- | --- |
| [MVT – Mobile Verification Toolkit](https://github.com/mvt-project/mvt) | MVT License 1.1 | Idea only: STIX2 indicator matching, root/jailbreak heuristics, security-settings checks, iOS stores (WebKit, addaily, Global Preferences, Shortcuts, Analytics-Journal) |
| [mvt-indicators](https://github.com/mvt-project/mvt-indicators) | — | Indicator feed format (files are loaded by the examiner, nothing is downloaded) |
| [FFS-Explorer](https://github.com/KlasScripts/FFS-Explorer) | GPL | Idea only: raw file browser, magic-byte typing, plist view, WAL/free-page SQLite recovery, timestamp decoding, hash sets, content search |
| [SignalToALEAPP](https://github.com/AndroidIosForensik/SignalToALEAPP) | MIT | Signal reactions |
| [ThreemaToALEAPP](https://github.com/AndroidIosForensik/ThreemaToALEAPP) | MIT | Threema groups, distribution lists and reactions |
| [peach-forensics](https://github.com/kalink0/peach-forensics) | Apache-2.0 | Regex search, daily-activity histogram, rule-based tagging, JSON export |
| [android-crypto-wallet-forensics](https://github.com/GabrielNeves24/android-crypto-wallet-forensics) | none stated | Idea only: wallet-address and seed-phrase scanning validated by checksum |
| [verichron-epoch](https://github.com/vermiliontides/verichron-epoch) | none stated | Idea only: evidence manifest with one root hash |

Data, formats and libraries:
- [BIP-39 English wordlist](https://github.com/bitcoin/bips/blob/master/bip-0039/english.txt), embedded.
- Android backup format from [AOSP frameworks/base](https://android.googlesource.com/platform/frameworks/base) (Apache-2.0).
- WebKit `ResourceLoadStatistics` formats from [WebKit](https://github.com/WebKit/WebKit) sources.
- Mobile country codes from the ITU-T E.212 list.
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT) and [Microsoft WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

Carried inside the exe (the full notices are in [NOTICE](NOTICE)):
- [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) (MIT) with [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) (Apache-2.0) and [SQLite](https://sqlite.org/copyright.html) (public domain).
- [PdfPig](https://github.com/UglyToad/PdfPig) (Apache-2.0): text of PDF pages.
- [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet) (Apache-2.0) and [XmpCore](https://github.com/drewnoakes/xmp-core-dotnet) (BSD-3, from the Adobe XMP Toolkit): media metadata.
- [Itinero](https://github.com/itinero/routing) 1.5.1 (Apache-2.0, with MoonSharp, MIT), [OsmSharp](https://github.com/OsmSharp/core) and [Reminiscence](https://github.com/itinero/reminiscence) (MIT), protobuf-net (Apache-2.0): estimated routes on this computer.
- [Leaflet](https://leafletjs.com) (BSD-2), [Leaflet.markercluster](https://github.com/Leaflet/Leaflet.markercluster) (MIT), [protomaps-leaflet](https://github.com/protomaps/protomaps-leaflet) (BSD-3) and [cytoscape](https://js.cytoscape.org) (MIT, the COE's graph), embedded in the exe and checked against the npm registry's integrity.
- Natural Earth country boxes (public domain) and GeoNames postal codes for Italy ([CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)).
- [Tesseract OCR](https://github.com/tesseract-ocr/tesseract) (Apache-2.0), [Leptonica](https://github.com/DanBloomberg/leptonica) (BSD-2) and the [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast) models (Apache-2.0), from the [Tesseract NuGet package](https://github.com/charlesw/tesseract).
- [FFmpeg](https://github.com/FFmpeg/FFmpeg) 9.0.2 (LGPL-2.1+, built without GPL or non-free parts by `tools/ffmpeg/build.sh`).
- The SILK decoder from [kn007/silk-v3-decoder](https://github.com/kn007/silk-v3-decoder) (MIT; SILK SDK © Skype Limited, BSD-style), for WeChat voice messages.
- ALEAPP and iLEAPP run on an embedded Python runtime ([PSF license](https://docs.python.org/3/license.html)) packaged with [PyInstaller](https://github.com/pyinstaller/pyinstaller) (GPL-2.0 with the bootloader exception).

Downloaded or queried only when the examiner asks for it:
- [whisper.cpp](https://github.com/ggml-org/whisper.cpp) (MIT) from its GitHub releases, and the OpenAI Whisper models (MIT) in ggml format from [ggerganov/whisper.cpp on Hugging Face](https://huggingface.co/ggerganov/whisper.cpp), each file kept only if its SHA-256 matches the published one.
- Offline maps from the [Protomaps](https://protomaps.com) builds of OpenStreetMap data with [go-pmtiles](https://github.com/protomaps/go-pmtiles) (BSD-3); road data from [Geofabrik](https://download.geofabrik.de), checked against its MD5; house numbers and places from the [Overture Maps Foundation](https://docs.overturemaps.org/attribution/). Map data © [OpenStreetMap](https://www.openstreetmap.org/copyright) contributors (ODbL).
- Online, after a Yes each time: [Nominatim](https://nominatim.openstreetmap.org) addresses and [OSRM](https://project-osrm.org) routes of FOSSGIS (routing.openstreetmap.de), at most one request a second. Online map tiles can be switched off.


LEXIS is an independent project. It is not affiliated with or endorsed by the LEAPP project, but custom modules can be updated to support LEAPPS official upstream.
