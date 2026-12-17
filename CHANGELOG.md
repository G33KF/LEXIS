# Changelog

## 2.1.0

ALEAPP is brought to upstream f8912f91 and iLEAPP to upstream d7993962 (2026-12-16): among the new public modules, Android RAM dumps (input type *ram* in Processing), Exodus Wallet and Telethon sessions. The LEAPP modules added or changed
give their rows only in a new run of the report.

The reserved (LE) modules are no longer published, neither as source nor sealed: each LE license carries them, sealed
with a key of its own (derived for that license) and marked inside with its id and holder, so a key or a module that
leaks names its license. The public folder of the modules holds only a note that they are reserved and given on request.
With a license installed the window title reads *LEXIS:LE - Lic.* and the holder's name, and the reports (artifact, chat
and Chain of Events exports) carry a *LEXIS LE license* row. Licenses issued before this version open nothing: issue
them again.

The licenses are now in English only: the LEXIS License 2.1 (`LICENSE.md`) and the LE License 2.1 (`LICENSE-LE.md`) keep
their terms, without the Italian text. New `ACKNOWLEDGEMENTS.md`: the LEAPP project, the contributors (Alessio
Ferrara) and the tools suggested next to LEXIS (UFADE by C. Peter, iCloudKitExtractor by Giordano Sconti).

### Added
- **The AI reads a large Chain of Events in time slices.** A COE too large for one request is read an hour at a time,
  a minute at a time around the anchor, each slice by itself, then a short synthesis of the slices; the
  reorganizations of the slices are merged into one to approve. Three modes in the AI review panel: *Quick* (default:
  positions as stays and moves, secondary events counted per minute, technical events only counted), *Thorough*
  (every event) and *Continuous* (one answer updated part after part, as before; its separate answers' reorganizations
  are now merged instead of discarded). A COE that fits one request is sent as before in every mode. A COE of
  several devices keeps each device's events apart in the condensed lines.
- **Three AI jobs on a COE:** *Explain with AI* gives the account under fixed headings; *Review with AI* now gives 3
  to 15 cited lines on which events matter and which do not, with the reorganization; *Ask the AI* is unchanged.
- **An answer is not asked twice.** The same job on the same events, in the same mode and to the same model opens its
  saved answer ("Saved answer of …"), with *Run again* to ask anew. The time a COE request will take is estimated
  from the model's last answers.
- **Statistics over every record, worked out once.** The parties, the positions and the user's activity count every
  record of every artifact (no limit of 500,000 rows): they are worked out in the background when the report opens
  and kept with it, so the next opening reads them back; worked out again only when the report or its AI-read tables
  change, or with a new LEXIS. The timeline's index is kept the same way: a case opens without reading every date
  again.
- **PDF previews.** The gallery and the documents show the first page of each PDF, drawn by the PDF reader built into
  Windows; *Open* beside a PDF of a record shows it in LEXIS's own viewer (*Open with default program* is still there).
- **COE kept as built.** A COE opens with the events collected when it was built: the report is not read again, also
  after LEXIS is closed. Changing the window, the zone or the tiers collects that view once and keeps it too. When the
  report's files changed after the COE was built, a line says so with *Rebuild*, which collects again (after a
  confirmation) and adds a version "Rebuilt from the report of …"; LEXIS never rebuilds by itself (a view first read
  after the report changed says it was read from the report as it is now). Portable cases
  collect at each opening as before. *Delete* (button and right-click menu in the saved COE list, asked first) deletes
  a COE with its versions, saved events and AI answers; the log of what was sent to the AI stays.
- **Map: filter by accuracy.** The map shows all points, or only those whose stated horizontal accuracy is up to
  10, 50, 100 or 500 m, 1 or 5 km, with or without the points that state none; the info line says how many the filter
  hides. The unit is read from the column header (m, km, feet, miles); speed and course accuracies are not used.
- **Data by application: the app's own files.** Each app has an *Extraction Files* node: the file view (tree, list,
  hex/text viewer, search, tags) over only that app's folders of the extraction (Android package folders, iOS data
  container, app groups and extensions, backup domains), opened down to each of them.
- **New public modules** from upstream, among them Paytm, PhonePe, Copilot, Hiya, Cell Broadcast Alerts, Google Chime
  notifications, Google Maps visited tiles, telephony traffic stats and UICC log (Android); Botim Poseidon, Depop,
  GMX/WEB.DE/1&1 Mail, locationd walking bouts and routined safety cache locations (iOS). The reader files Paytm,
  PhonePe and Session under their app, reads the GMX/WEB.DE/1&1 mail body, the time zone from *Persistent Properties -
  Store Records* and the SIM numbers of the UICC log.

### Changed
- **Where to request an LE license.** The reserved-module notice in the processing log, the LE plugins window and
  the LE license (version 2.1) give the address for license requests: info@gk-forensics.com, https://gk-forensics.com.

- The decryption of the WhatsApp and WhatsApp Business local backups (crypt12, crypt14, crypt15) is a reserved
  module, unlocked by an LE license like the WeChat decryption. Without it the backups are listed as not decrypted,
  with that reason; upstream ALEAPP does not decrypt them either.
- Every LEXIS-only decryption is now a reserved LE module: Android backup passwords (ABdec_LE), AndroidX
  EncryptedSharedPreferences via Tink keysets (KSdec_LE), Locked Secret Calculator Vault media and index
  (LVdec_LE), and Secret Calculator Photo Vault PIN unwrap and media (PVdec_LE). Without an LE license each
  artifact lists the data with a "reserved module" note; the public copy does not carry the crypto source.
- The C# reader's native vault PIN search and media decrypt (VaultCrypto, VaultUnlock, VaultUnlockModule) is
  excluded from the public edition; the module registry discovers builtins by reflection so the reader compiles
  and runs without them.
- **Upstream of 15/12.** Android binary XML (ABX) strings are read as Android writes them: lengths and references
  unsigned, NUL and half-emoji characters kept (upstream's reader replaces LEXIS's own fix of long strings). iOS:
  WebKit operating dates only at UTC midnight, Maps Sync waypoints split in two parts joined, StatusKit and Key
  Transparency rows kept when a stored plist is damaged, iOS version from synced crash reports only from the system
  CrashReporter, newer iOS build numbers. LEXIS's additions to Maps Sync, StatusKit, Key Transparency and WebKit stay as
  extensions of the new public modules.
- **Upstream now reads what our proposals added; LEXIS keeps every extra as an extension.** Persistent Properties,
  SMS/MMS backup, Firebase Installations, Huarenjie, Session messages, WhatsApp message content, cards, LID map and
  profile photos (Android); ProtonMail keychain, Viber call remnants, Global Preferences, WeChat zstd media and Moments
  (iOS) come from the public modules, and what LEXIS showed beyond them comes back as extensions of those modules: the
  run-log line for oversized property stores, Magisk mirror copies of the SMS/MMS backup read when they are the only
  copy, the Firebase auth and refresh tokens, the Session database path, the WhatsApp Package column, Business paths,
  Edited At and the content of channel messages, the Calculator+ decrypted copies, the videos, the vault folder and the
  PIN file of older builds, the Global Preferences and WeChat source files, the WeChat carved and search-index deleted
  rows and edit history. Public columns keep upstream's names and order; LEXIS columns come after them. If an extension
  no longer applies, LEXIS falls back to the public module.
- Public artifacts with no time column no longer write to the timeline, as upstream does now; the artifacts only LEXIS
  publishes keep writing to it.
- **LEXIS License 2.1.** The LEXIS code and modules stay under the LEXIS License also where they extend, load or
  reproduce parts of an ALEAPP or iLEAPP module, and so do the LEXIS changes to their files; only the parts reproduced
  from ALEAPP and iLEAPP keep the license decided in their official repositories (today MIT). Every file of the
  lexis_artifacts folders is a LEXIS module, with or without the notice, except the unchanged public copies in base/;
  the analysis views (how LEXIS orders, links and presents the raw data) are named among what it protects.
- Google Photos (Android) no longer writes a second timeline event per photo from *Captured Timestamp*: upstream now
  reads it as the local time of the capture, not UTC, so that event was one or two hours off. *Timestamp* stays.
- Deflate64 zip members (KAPE triage zips) are read: inflate64 (LGPL-2.1, listed in NOTICE) is bundled.
- The zip seeker of upstream (Deflate64 members, Windows path case) keeps the LEXIS reading of UTF-8 names and of the
  UFED/UFADE zip extras, now matched case for case as upstream matches backup paths.

### Fixed
- **Closing a case while a job still reads its zip extraction.** A view or background job (the gallery's AI, for
  instance) reading from a zip extraction when the case closes, or the extraction is located again, now finishes its
  read before the zip closes; a later read skips the file like any unreadable one instead of failing on a closed zip.
  From Alessio Ferrara's fork ([@Medvjed80](https://github.com/Medvjed80)).
- **The Secret Calculator Photo Vault unlock works with an LE license.** The reader's PIN search and media decryption
  (right-click the vault inventory, *Vault*) travel as a sealed assembly (VUdec_LE) that the license opens, like the
  sealed engine modules; without a license the action is not offered. The vault rows no longer name a tool LEXIS does
  not ship, and Tools > LE plugins lists VUdec_LE with the other reserved modules.
- The public export no longer stops when only the upstream proposals folders hold edits, and the release build seals
  the reserved modules again (it looked for a key file the license program no longer keeps).
- The public copy of LEXIS builds again without the reserved vault code, its tests no longer refer to it, and the sealed Secret Calculator Photo Vault module matches its source.
- The AI review of a COE no longer marks as wrong a time it copied from the events sent or from the question (a duration, a UTC offset, the window read, the question's hours).
- **The text of every database row is searched.** The search in the extraction's files read at most 200,000 rows of
  a database: it reads every row of every table now, streamed into the case's text index, blobs up to 200 MB
  included. A table that cannot be read, a table that stops part way (a damaged page) and a -wal or -journal the
  extraction could not give are written in the file's method, its status "text, part not read"; the search line
  names every file whose text is not, or only partly, in the search ("files NOT searched in full").
- **A file whose reading stops part way is never recorded as read.** Its text is taken out of the index and the file
  is listed as unreadable, so the next search tries it again.
- **A damaged tar.gz says which files it could not give.** A file of the tar.gz that fails is reported and the pass
  goes on; a file cut short by a damaged archive is reported too, where before it was read as if it were whole. The
  keyword search keeps the matches read before the cut and says the keyword is not known to be absent from those
  files; the media hash comparison of the indicators lists the files whose hash it could not compare; the
  unparsed-stores list shows them as "Not readable from the extraction", and a database read without its -wal or
  -journal says so.
- **Pictures in the chats no longer stall the scrolling.** A bubble's picture is decoded off the screen's thread, two
  at a time, its size kept meanwhile so a chat opened at a message does not move; the last 64 are kept, one that
  failed is tried again, and the kept pictures are dropped when the reports close.
- **XML nested thousands of levels deep** (an XML value, a Word document) is shown as plain text instead of stopping
  LEXIS.
- **The portable case says when its own disk is full**, instead of blaming the extraction's files.
- OCR running while a search reads a large database stops with a message instead of an error; a common-contacts
  comparison of a report closed while it ran is not kept in memory.
- **Chats: direction not recorded.** A message whose artifact records no direction (an empty cell, "Unknown", "Other (record type …)") is shown
  centred in grey, in LEXIS and in the HTML export, with a note that whether it was sent or received is not known; it
  is no longer drawn and counted as received, and the *Received* filter leaves it out.
- **Chats: wording.** The filter is *Deleted, recovered or not active* (it also lists chats only missing from the
  active database); a live message of a chat the module records as deleted reads "Message live · chat deleted (as
  recorded)".
- **Crypto addresses named as secrets.** An address whose checksum holds is reported whatever its column or JSON
  path is called ("auth_token", "session.hash"); only the addresses with no checksum (Solana, lowercase Ethereum)
  are still left out under such names, unless the value's own name says address ("session.tokenAddress").
- **Mouse wheel over tables shown whole.** The wheel over a table or list that does not scroll itself (the
  Statistics tables) scrolls the page around it.
- **Underscores in menus.** Tag names and case or module names with "_" show it in their menus.
- **A case closed while its extraction was being listed** no longer leaves the extraction's zip open and locked.
- **Settings.** A settings file that cannot be read at start is copied to settings.json.bak before LEXIS writes it
  again; a save that fails is written to the error log (the settings stay in memory and the next save writes them).
- **One temporary folder per running LEXIS, emptied at the end.** Each LEXIS keeps its temporary copies in its own
  session folder, deleted when it closes; another LEXIS deletes only the folders of a LEXIS no longer running. Each
  processing run has its own folder, given to the engine as its TEMP, deleted when the run ends, also when it is
  cancelled, together with the decrypted carving copies a cancelled run leaves in its report folder.
- **Table thumbnails without stutter.** The pictures of a table's media cells are decoded in the background, the rows
  on screen first, then the rest of the table while it stays open, each once; closing the table stops it.
- **Dialogs fit their screen.** A dialog opens within the work area of the monitor it is on, not the primary one; in
  the Modern theme one taller or wider than that screen fits it at any text size.
- **iOS modules written by LEXIS read only their app's containers.** A store in an app container is found by a path
  from the container on, and only the files of containers whose iOS metadata names the app (or its extensions and app
  groups) are read; a same-named database of another app is skipped and said in the run log.
- **COE graph and story follow the window.** The graph fits again when its window is maximized or resized, unless the
  view was zoomed or moved by hand (*Fit* still refits it); in the story one wheel notch moves about a card, not a
  third of one.
- **An AI model repeating itself is stopped.** Answers from LM Studio, Ollama and the OpenAI-compatible servers are read
  as the model writes them: when it writes the same text again and again (a block repeated over 8,000 characters), LEXIS
  closes the request, keeps the answer up to the first copy and marks it cut off, so the model stops instead of filling
  its whole context. The model is not reloaded for it (it would loop again); a COE read in parts sends that part again
  in smaller pieces, as for an answer cut by a full context. The send log says «the model was repeating itself».
- **WhatsApp and WhatsApp Business apart in every view grouped by app.** An artifact of the LEXIS WhatsApp modules
  holding the rows of both apps (iOS keeps them in one table) is listed in Analyzed Data under each app with only its
  rows, named "(WhatsApp Business)" when its name says WhatsApp, and so is one holding only Business rows; the content
  tiles of the summary, the accounts, the contact and call statistics and the common contacts across devices read the
  app of each row. The statistics and the common contacts counted the "WhatsApp Business - …" artifacts as WhatsApp.
- **Indicators: the scans of every cell (root and jailbreak traces, crypto addresses, STIX sets, tag rules) run on
  every core**, the tables read in blocks of rows, and a value a column repeats is checked once: the same matches, in
  the same order.
- **Processing window.** The output folder offered is the last one chosen (also in another LEXIS); *Cancel* and
  *Close* work during a run; the window is compact in the Modern themes too, the modules in a list grouped by category.
- **The case archive opens again as a case.** Beside the zip LEXIS writes `<name>.lexiscase`, and the zip holds a
  README.txt (listed in SHA256SUMS.txt) saying how to open it; the installer opens `.lexiscase` files with LEXIS.
- **Several LEXIS at once (portable copies too) mix no data:** each run reads the report it wrote, a case file is
  never saved over a change another LEXIS made (it says so), one LEXIS at a time reads the text of a case's files,
  source copies, recent cases, the last output folder, the error log and the MCP port no longer collide.
- **Statistics** name the chat and call artifacts too large to be counted, and read the party of a JID or of a sent
  message as the report gives it; a text column of numbers sorts by value; the date search matches the time as the
  grid shows it; app ids with "_" and WhatsApp server ids are no longer taken for phones or mails.
- **Interface:** table and chat headers wrap on narrow windows, the statistics scroll sideways, the Chain of Events
  lists the events it could not draw and draws no label over another, a note being edited is saved, and removing
  tagged notes is asked first.
- **Reports stay inside their folder:** a tar, zip or iTunes backup entry with a rooted name, a drive or '..' is written
  inside the report, never elsewhere on the disk; a file-search error, a broken keybag or an interrupted Android backup
  no longer ends the whole run.
- **Positions a chat or a route only names** (a received location, a route's start or end) are marked as such on the
  map and left out of zones, co-presences, the Chain of Events co-presence rule and the device's route line; two devices
  near in time at a zone are no longer shown as together.
- **The same Android database under /data/data and /data/user/0 is read once** in the LEXIS modules that read it twice;
  WhatsApp group calls without a message have no sender; a WhatsApp backup that cannot be decrypted says whether the
  evidence or the report folder is at fault.
- **Evidence browser:** downloads are blocked; Claude CLI reads only its working folder; Gmail bodies are inflated only
  up to a limit; carving and vault working copies stay in the report folder and apart.

## 2.0.1

The first public release since 1.2.5. Versions 1.2.6 to 1.5.0 were not published: their entries below are part of
this release. ALEAPP is brought to upstream d3bec722 and iLEAPP to upstream b8885e3b. The LEAPP modules added or
changed in this version give their rows only in a new run of the report.

### Added
- **New LEXIS modules for data no upstream module reads** (checked against ALEAPP and iLEAPP, their pull requests and
  issues). Android: *WePlan SDK - Locations and Cells* and *Wi-Fi Networks Scanned* (the measurement SDK some apps
  embed), *Samsung Secure Wi-Fi - System Events*, *Samsung Find My Mobile - Scanned devices*. iOS: *WhatsApp - Search
  Index Entries Not In ChatStorage* (text the search index keeps for messages the chat database no longer holds),
  *WhatsApp - Recently Searched Chats*, *Message Parent Links*, *Business Profiles*, *Waze - Cached Voice Prompts*. They
  give rows in a new run of the report.
- **MCP server: the whole case.** Its search also covers the text read from the extraction's files and the AI results;
  new tools give the report's data (`case_info`), the examiner's tags and notes (`list_tags`), the AI results by kind
  (`list_ai_results`) and a file's whole text or one AI result (`read_text`).
- **Indicators: Anomalies (AI).** Each function of the Indicators view has an «Anomalies (AI)» button (with AI and a
  text model on): the AI reads the records the run shown read and its matches, and lists what stands out, each point
  with its record, column and value in quotes. A line that cites no record sent is marked NO SOURCE, one that quotes a
  value its record does not hold VALUE NOT FOUND. The answer is kept as an AI result tied to the run.
- **Theme: Classic or Modern, light or dark.** *Settings > Interface > Theme*: Classic (the look of earlier versions,
  unchanged) or Modern, with Light or Dark; applied when LEXIS starts again, like the language. Modern also uses the
  Windows Fluent theme for the standard controls. The fixed colours of the views (surfaces, warnings, errors, AI,
  integrity, selection) come from the theme; in Modern Dark the record window takes its background and text from it,
  and the AI-busy hourglass is dark on its light badge in every theme.
- **Check if AI Generated (images).** Right-click pictures in the gallery, an artifact's thumbnails or a chat, or
  *AI > Images*. With no model LEXIS reads the file's own indicators: C2PA content credentials and their claim generator
  (signature not verified), the IPTC digital source type, generation parameters in PNG text, a generator or an AI
  editing app named in EXIF or XMP, the XMP edit history, a modify date apart from the date taken, a generator's size
  without camera metadata; camera metadata count against. Two grades, generated and edited, from none to very high,
  never a percentage; what the file declares is marked as such. With AI on and a vision model, the model gives a
  second opinion on the image and its indicators that moves each grade by one step at most (a declared grade is never
  lowered). The tile shows *AI* in orange or red, *AI* struck through when checked with no sign of it (grey for a weak
  indicator), nothing when not checked; Details has a *Check if AI Generated* section with every indicator, and the
  exports carry them. A HEIC shown as JPEG is checked on its device file; without it the picture is not read and not
  sent. A review aid, not a finding.
- **Text size and icon size.** *Settings > Interface*: 100-200 %, applied at once to the whole interface (menus,
  tooltips, drop-downs and context menus included), drawn as vectors with no loss of sharpness; fixed-size dialogs grow
  within the screen.
- **Installer.** Each edition also comes as a per-user installer (no administrator rights) with its license page, a
  Start menu entry and an uninstaller; the single exe still runs without being installed.
- **Offline map for uncovered positions.** When positions fall outside the installed offline maps, the map offers to
  download an offline map for their area only, once per area.
- **Exports show what LEXIS shows of a file.** Every HTML export (artifacts, tagged records, chats) writes beside each
  preview the facts of the file: device path, module and artifact, size and hashes of the verified copy, the recorded
  and file-system times, embedded metadata and GPS, tag and note, the messages that sent or received it, the other
  records naming it, the AI analyses citing it and its transcription.

### Changed
- **One LEXIS; the LE modules travel sealed.** LEXIS-LE is no longer a separate edition. The reserved modules (today
  the decryption of WeChat for Android) ship in LEXIS encrypted and signed, and an LE license unlocks them: a personal
  `.lexislicense` file, given on request for lawful use (`docs/LICENSE-LE.md`), imported from *Tools > LE plugins*, which
  shows the holder, the expiry and the state of each reserved module. The engine opens a reserved module in memory and
  the run log names the license that unlocked it; without a license the log says the module needs one and the rest of
  the report is the same. Who has LEXIS-LE installed uninstalls it, installs LEXIS and imports the license received.
- **Unparsed stores: one Analyze box, the whole app.** Analyze reads every store of an app's data (databases,
  preferences, property lists, JSON, XML); the Complete column is gone. *Analyze the whole app with AI…* makes the
  selected app's analysis view from its data of the report and all its stores, read with recipes and joined. The files
  an app installs (iOS app bundles, Android APKs) are no longer listed as stores nor sent to the AI.
- **Communications: WhatsApp by the app its rows come from.** A category whose rows all come from another app's
  package (the legacy WhatsApp module reading WhatsApp Business) shows under that app, with its backups and recovered
  records; receipts, reactions and system events are no longer taken for chats.
- **Gallery: App filter as a checklist** with a search box, Check all / Clear all, named apps first; the extension list
  gets the same search box.
- **License: LEXIS License.** LEXIS is no longer under the MIT license but under the LEXIS License (`LICENSE.md`).
  It stays free to use as provided, for any analysis, professional work included, and to redistribute unchanged,
  free of charge; using its code to build other software, or taking its functions and code into other products or
  reselling them, needs the written permission of gk-forensics (info@gk-forensics.com). ALEAPP, iLEAPP, the
  modules derived from them and the code proposed to those projects stay under the MIT license; third-party
  components keep their own (`NOTICE`). Versions published earlier keep the license they were published with.
  `LICENSE-LEXIS-MODULES.md` is removed: the LEXIS modules are under `LICENSE` too.
- **Two editions: LEXIS and LEXIS-LE.** The public edition no longer decrypts WeChat for Android: the key of
  `EnMicroMsg.db` is derived from the device, Tencent has asked GitHub to remove tools that decrypt it (17 U.S.C.
  § 1201) and ALEAPP removed its own module. It still reads the plain stores (Moments, the account files, an
  `EnMicroMsg.db` decrypted before the extraction, carved too) and names an encrypted one in the log as not read.
  LEXIS-LE, which also decrypts it, is given on request for law enforcement, the judiciary, forensic work with legal
  standing and forensic research (README, Editions). WeChat for iOS, not encrypted, is the same in both.
- **Indicators: one row per function.** The view has a row for each function (indicator files and hash sets, root or
  jailbreak traces, security settings, crypto, tagging rules) with its last run and «Run shown» to show an earlier
  one; the matches of every function are listed together with a Function column. «Only what changed since the
  previous run» (1.2.14) is removed: a forensic copy does not change between runs.
- **ALEAPP and iLEAPP brought to upstream.** ALEAPP goes from ae674ccf to d3bec722 (through 18fe180e, eed4c44a and 933746c0),
  iLEAPP from c2398578 to b8885e3b (through 71d0b465, 1cac6390 and 8bf6a459), with the LEXIS patches of both cores merged again
  on the new code. ALEAPP's weChat module, removed upstream, is kept whole, its decryption in LEXIS-LE only (below). The report LEXIS reads and the lines of the processing log it follows are unchanged. The last upstream
  commits bring *Chromium - Visit Annotations* (Android and iOS) and *Chromium - Link History (visited_links)*
  (Android); a settings_secure.xml cut off inside a closing tag keeps its last setting, and Notification History reads
  settings_secure.xml with the same reader.
- **Our proposals now in ALEAPP: the public module runs.** Upstream merged thirteen LEXIS proposals; where the public
  module now reads what the LEXIS one read, the LEXIS module is retired, otherwise it keeps only what it adds, as an
  extension. Retired: bunq, Google Password Manager, Play Protect, Call log (contacts provider calls.db), Private Photo
  Vault (now with Video Thumbnail Path), the Facebook Messenger calls party (the public Thread Participants), the
  separate ColorOS Calculator (*Calculator - History* reads the ColorOS Expressions.db) and the LEXIS boot build
  fingerprint and kernel copies (the public *Boot Build Records*; LEXIS keeps *Last Header*). Reduced to what LEXIS
  adds: *Gmail - App Emails* (Folder, Read, To, Field 3 Addresses, Source File after the public Field 2/4 Addresses,
  Thread Sender, Labels and Android User), *Google Maps Directions* (Via, Copies, Row IDs, URL Reading, Source File),
  the HONOR gallery (Delete Package, Delete App Name, Row ID, carving), ColorOS File Manager (Source File, the recycled
  file found in the extraction, carving), *Calculator - History* (Stored Bytes, Flags as stored, carving). Rebased on
  the new public code: AllTrails, Bluetooth GATT, SIM info (the new SIM slot, carrier and IMS numbers), TextNow (its
  Conversation Preference Files are now in the public Conversation Files), AirTag (upstream removed *Last Scan* and
  *Passive Scan*; LEXIS keeps the deleted scan records from the write-ahead log). The carving of deleted rows follows
  the new SMS/MMS, Slack, Houseparty, Kik and Google Messages modules.
- **Views saved on keys or columns that changed again** need saving again: `coloros_calculator_history` is
  `google_calculator_history`, `lexisBootBuildRecords` is `bootBuildRecords`, `textnow_conversation_prefs` is
  `textnow_conversation_files`; in *Gmail - App Emails* From and From Name are the public Thread Sender and Thread Sender
  Name, Cc (field 2) is Field 2 Addresses, Bcc (field 3) Field 3 Addresses, Field 4 Address Field 4 Addresses; in the
  HONOR gallery Source File is Source DB; bunq and Google Password Manager move to the public categories *Finance &
  Payments* and *Accounts & Credentials*.
- **LEXIS modules as extensions of the public modules.** A LEXIS module that reads the same data as a public module
  and adds to it is now an extension: the live public module with the LEXIS part applied when it runs, so upstream
  changes outside that part reach it. The public columns keep the public values, the LEXIS readings are added columns,
  and an extension never gives fewer rows than the public module. When the LEXIS part no longer applies to a new
  upstream, the public module runs under its own name and the log says the extension was not applied. Data no public
  module reads stays in LEXIS's own modules; a LEXIS module whose data a public module now covers in full is retired.
- **ALEAPP extensions.** accounts_ce (Account Extras), appOpsHistoryXml (the Android 10 form and its op names),
  chatgpt2, siminfo, googleMapsGmm, allTrails, honorMediaLibrary, skout, textnow, gmailEmails, instagram (before, a
  whole copy), bluetoothGatt (Bluetooth GATT Cache - Attributes), chromeShortcuts and chromeAccounts (also Samsung
  Internet, Android System WebView and Opera), Threema (groups and distribution lists) and persistentProp (Persistent
  Properties - Store Records).
- **iLEAPP extensions.** lockdownEvents, preferencesPlist, viber (Viber - Call Remnants only), weChat,
  nsurlsessiondTasks (before, the LEXIS background transfers module), findMySearchpartyd (before, the LEXIS Find My
  beacons module) and deviceName (before, part of the LEXIS device lifecycle module). Software Update and Restore, the
  Weather locations upstream does not read and the Find My safe locations stay LEXIS modules.
- **Retired, now covered upstream.** ALEAPP: Samsung Notes, Google Translate (now under *Productivity*, its upstream
  category), Settings Secure, SimpleStorage app launch, Chromium - Top Sites (the public module now keeps the rows of
  a Top Sites table without a redirects column), the chat view of SMS Backup and Restore, WAMR in the recovery apps
  module, the events of Digital Wellbeing (its app settings stay) and the Keystore2 keys and grants: the public
  *Keystore Key Entries* takes their place, with the deleted records of persistent.sqlite carved; the legacy VPN
  profiles stay. iLEAPP: the WebKit website data module, the LEXIS copy of TikTok and the part of the Weather
  locations upstream reads.
- **Browser artifacts from the public module.** The browser readers are the versions ALEAPP pins (ccl_chromium_reader
  1e09f07, ccl_mozilla_reader eb5053d). The new reader skips a simple cache file it cannot open and writes it in the
  log; that was all the LEXIS browser module did, so it is retired and the 28 browser artifacts run from the public
  module.
- **Keys that changed, for saved views and comparisons.** ALEAPP `get_chromeShortcuts` is now `chromeShortcuts`,
  `get_chromePreferencesAccounts` is `chromeAccounts` (*Chrome Accounts*, shown on the Google card of the accounts;
  the old name still works for cases already processed), `keystore2_keys` and `keystore2_grants` are
  `androidKeystore2Keys`, and `persistentBootReasonHistory` is gone (the boot reasons are in the public *Persistent
  Properties - Matched Text Observations*). iLEAPP `nsurlsessiondTransfers` is now `nsurlsessiondTasks` and
  `webkitStorageOrigins` is `webkit_website_data_origins`. LEXIS does not map an old key to the new one.
- **Columns that changed.** *ChatGPT - Conversations*: the public order, then Attachments and Attachment Names.
  *WeChat - Messages* (iOS): the 7 public columns first. Skout and TextNow: the public columns first under their
  names; a Skout sender without a users row is «(local user)» as upstream, its id stays in From User ID. *Google Maps
  Directions*: one row per record and URL, as upstream (a URL repeated in several records was one row); Copies, Row
  IDs and URL Reading are added columns, and a record whose /dir/ is not a well-formed string field stays, read as
  upstream reads it. AllTrails: the public columns with the public values (created_at and line_geo_stats as stored),
  then added columns, among them Created (UTC), the Summary readings and Region Name. siminfo: MCC and MNC are the
  public columns, filled from the older integer columns where the table has no string ones (the two LEXIS columns at
  the end are gone). Bluetooth GATT cache: File Modified replaces File Time.
- **AI analysis of an app reads all its data.** The analysis view reads the app's data as its node shows it: its own
  artifacts (only its rows when other apps own them too), the rows the other artifacts give it, user and technical
  data, and its stores in the extraction that no module gave records, in one request; an app with no artifacts of its
  own is analyzed from those stores. A filtered table is copied with its report rowids into a temporary database
  deleted after; the report is only read. *Data by application* is above *Analyzed Data*.
- **One AI analysis at a time, with Stop.** A second AI analysis is refused while one runs; **Stop** in the status bar
  (or closing the report) ends it, and what it had already saved stays in the case and shows in the tree. An app larger
  than the model's context goes over several requests (the model is first reloaded with a larger context where LM
  Studio allows it); a table is never cut.
- **Census of the unparsed stores.** The processing window has a choice to make the census right after the parsing
  (on by default); off, it is made in the background when the case first opens. The device overview gives the census
  in one line under EXTRACTION, with a link to *Unparsed data analysis*.
- **Chain of Events.** The Story closes up around the subjects chosen (only their steps, no technical bands). In the
  Graph, *Only proven ties* follows the same file and the same message on the other phone and the same party as the
  anchor, and a person or an app reached by a proven event is proven. An AI request in progress is shown beside
  *AI review*; a second one while it runs is said, not dropped.

### Fixed
- **WhatsApp iOS:** LIDs named from LID.sqlite (participants with phone and LID); calls stored as type 59 without a
  CallHistory row read from their call log; every message type named in the chat with what the message holds (contact
  card, coordinates, deleted message ID); a missing media file says whether the extraction is unreachable or holds no
  file of that name.
- **Signal Android:** a person is named as Signal names them, the address-book contact before the profile name;
  Signal - Contacts gets a Profile Name column.
- **Timeline and grids:** the timeline says it is loading until its first rows show; walking a grid no longer reads
  every page, and the day histogram builds only the bars in sight (the view froze on large cases).
- **Review fixes:** the iTunes Manifest.db is read from a copy, never opened in the evidence; an expired LE license is
  shown as such; the carver notes files over 2 GB; searches name the artifacts they could not read; pseudonymization
  fails closed and is retried.
- **Google Maps Directions: URLs across Java block boundaries.** A gmm_storage_table record that is a Java
  serialization stream holds its data in blocks of 1024 bytes; the block headers are now removed before a URL is read,
  so a URL that crosses a boundary (6 of the 17 URLs of the public test images) no longer carries header bytes in its
  coordinates.
- **ChatGPT - Conversations**: a message whose parts is a number or a boolean instead of a list no longer fails the
  artifact.
- **Background URL Session Tasks (iOS)**: an XML blob that does not parse in the current request or the error gives
  an empty cell instead of failing the artifact, and a URL stored relative to a base NSURL is joined to that base.
- **Signal (Android)**: a database opened with a secrets.json key that names no Android user no longer logs that it
  was opened with another user's key.
- **AI pseudonymization: an app is not a person.** An Android account named after its app (Threema, WhatsApp, TikTok)
  made that name a person's, so the app's name, and a category's, became PERSON_n wherever it was written, the names
  of the artifacts the MCP server lists included. A name that is a category or an app of the case is no longer masked.
- **File System Events (iOS): Communications & Accounts no longer fails, and %TEMP% is left clean.** The FSEvents
  cache the iOS artifacts share stayed open after each read, so Windows could not delete it: the next artifact that
  rebuilt it failed (WinError 32) and a cache of about 3 GB stayed in %TEMP% after every run of a full image. The
  cache is now closed after each read.
- **Paths on Windows: media and labels that depend on a folder name.** A few LEAPP modules recognise a file by a
  folder in its path, written with slashes, while on Windows the files are staged with backslashes, so they missed:
  **Kik Attachments** linked no picture (DCIM/Kik, the chat pictures and the temporary files), **Samsung Trash** left
  the Media column empty, **My Files Operation History** did not name the Secure Folder user, **Zangi Messenger
  (iOS)** linked no media to its messages and **Chromium Open Tabs (iOS)** labelled Incognito tabs Normal and left their Bundle ID empty. The path is
  now read with slashes too; the file is still opened by its own path.
- **Weather - Last Fetch by Coordinate (iOS) on older Weather databases.** The public module, which took over the
  Weather fetches from the LEXIS module retired in this version, reads latitude and longitude columns that an older
  lastFetch table does not have (id, timestamp, products): the artifact gave no row. There the pair is read from the
  id, which holds it.

## 1.5.0

Everything since 1.2.17 (1.2.18 to 1.2.20 were test builds). The LEAPP modules added or changed in this version give
their rows only in a new run of the report.

### Added
- **Census of every store, made by itself.** When a case opens, and at the end of every processing, LEXIS lists each
  store of the extraction (database, plist, XML, JSON, LevelDB…) with its coverage: *parsed by a module* (an artifact
  with records names it exactly), *read by a module without records*, or *not read by any module*. A file that a
  module's pattern only matched stays *not read* and says so. A case made by an earlier version gets its census in the
  background at opening, one case at a time.
- **Unparsed data analysis, by app.** The view lists the apps of the census with their stores, readable stores,
  databases, rows, types and recipes; by default the stores no module reads, *Show all* the parsed ones too, with a
  text filter on app, path, type, note and coverage. The checked apps are analyzed with the AI in one run, with their
  databases only or complete. On a store a module already parses, *Deepen with AI* sends the store with the artifacts
  that read it and asks only for what they leave out; batch enrichment and module generation never send a parsed store.
- **AI recipes tell what an app and a store are.** A recipe now carries the app's description, what each store holds
  and a LEXIS category for each table, chosen from the list (a category not in it is left out). *New Parsed Apps (AI)*
  shows each app with its description and each store as *Title (file)*.
- **Blobs read by their content.** A blob column of an unparsed store counts what its blobs hold (bplist, gzip, zlib,
  image, JSON, XML, UTF-8, UTF-16, protobuf, hex); a recipe column can name the decoder to use, and a value its decoder
  does not read is shown in hex and flagged. The review and the extracted table say how many were read.
- **Joins between the tables of an app.** The AI proposes which column of a table is the key of a row of another table
  of the same app, across its stores too. LEXIS checks every name against the schema, measures each join on every row
  and applies only those at or above the examiner's threshold; the result is kept in the case as the app's Analyzed
  Data, with *Validate joins* and *Reject joins*.
- **An AI view of an app already read.** Right-click an app of *Data by application*: its own artifacts go to the AI as
  the facts of their columns (three rows each and the values their columns share), the AI proposes a view, and LEXIS
  checks every name, reads every row and applies the joins at or above the threshold. The view shows under *AI
  Analysis* in the app's node, as a conversation when the AI labels it so, with *Validate* and *Reject*; each row keeps
  the report table and row it came from.
- **A LEAPP module from the validated recipes of an app.** LEXIS writes the ALEAPP or iLEAPP module of the app's SQLite
  stores and its test, runs it with LEAPP on the same extraction (that module only), compares every row with what LEXIS
  reads with the recipes, and installs it only when every row is the same; installed modules run on every processing.
  *Import module…* shows what a module imports and declares, loads it alone with the Python that will run it, and
  names a missing import or a syntax error instead of installing it.
- **Chain of Events: country indications.** The call log's country code, the country of an operator's roaming welcome
  SMS and a network's mobile country code (an MCC column, or the first three digits of an operator's MCC+MNC, named from
  the E.212 table) are on the event and in a *Country indications* section of the summary. They are the network's
  country, inferred, not the user's place; a SIM's own code is never used.

### Changed
- **Chain of Events: every communication names its app** (SMS/MMS, SMS/iMessage, Phone call log, Gmail…), also when
  its account or party is not identified; a «None» party reads as unknown. A long text or a call written again at the
  same second in one table (an import, an iPhone migration) is one event with its copies, and two artifacts of one
  database share their conversation party.
- **Chain of Events: statistics buckets grouped.** Network, battery and usage statistics buckets are grouped in runs of
  two hours and counted in the technical badge; a bucket is drawn alone only when its app has a user event of the same
  device inside it. The AI review's headings follow the language of the answer.
- **Encrypted stores, with or without secrets.json or a keychain.** Session tries every key of `secrets.json` (one per
  Android user) and opens a database only with the one whose HMAC verifies; Signal and SimpleX open each database with
  its own Android user's key first, the others only when it does not open, and refuse a key that authenticates no page;
  Proton Mail (iOS) takes its keys from the keychain given or found in the extraction. Without the file: no rows and no
  error.
- **App Ops history (Android) read by the standard module, extended.** The LEXIS module is retired (its times were 15
  minutes late against the standard one); the standard module now also reads the Android 10 form, names the op codes
  of Android 10, and adds History File, Stored Begin and Stored End and a summary per package, UID and op.
- **Facebook Messenger calls name their party** in an end-to-end encrypted thread, from the thread's participants, the
  account left out.
- **Android system lists in their group.** *Dynamic Code Loading - Loaded Files* and the disk statistics are under
  Installed Applications, *Network Policy - App Policies* under Network Usage.

### Fixed
- **Zip names with accents, emoji or Chinese characters.** Zips that store their names in UTF-8 without the UTF-8 flag
  (as some acquisition tools write them) were read as cp437 by both LEAPPs, so those files never matched their module's
  pattern and were not staged. They are now read as UTF-8; a real cp437 name stays as stored.
- **iPhone advanced logical zips: a database and sidecars of another moment.** When the backup holds a database and
  the AFC area holds only its `-wal`, `-shm` or `-journal` from the live file system, those sidecars are listed apart
  instead of being applied to the backup's database, which SQLite then read as malformed (Photos.sqlite).
- **«Factory Reset Reason Present: no» is not a wipe.** A no, false, 0 or none value no longer reads as a life event.
- **WeChat (Android): payments from an older table** without `receiveTime` keep their status (the whole query failed);
  an unreadable `userinfo` no longer stops the voice notes.
- **Details: the times of a file** say why they were not read instead of leaving a gap; a picture derived from a device
  file (a Chrome cache entry) shows that file's times in the Source section.
- **Unparsed data view**: one column squeezed the others to a few pixels; the columns have fixed widths and the lists
  scroll.

## 1.2.17

### Added
- **Chain of Events: a question to the AI, answered from every record of the window.** «Ask the AI» sends the
  examiner's question with every record of the window, the technical ones included, each with its source artifact, its
  app and all its filled fields. The answer comes as Answer, Evidence and Limits, each line with its sources, and is
  kept as an AI result with a version of its own. The earlier request is now «Reorganize with AI».
- **Chain of Events: the AI review reads as a forensic consultant's account.** «Review with AI» answers under five
  headings, and the events sent to the model carry the people involved. A COE too large for the model is sent in parts
  sized from the context the model has loaded; when an answer and a further part no longer fit together, that answer
  is closed and a new one starts, numbered, so none is lost or left half.
- **Chain of Events on a file or an element.** «New COE on element» takes a file name, a number, an account or a text
  (three characters at least) and searches it in every artifact of every device. Each time of a record that names it
  is an anchor with five minutes each side; windows that touch are merged and the axis lays them end to end, with a
  dashed line where time is skipped. Records that name it and have no date are listed under the lanes, never drawn.
  A phone number is searched by its last nine digits too (a record where they are only inside another country's number
  is left out); a date is never searched by its digits. The earliest 2000
  dated records are kept and the others counted; the first 500 with no date are listed.
- **Chain of Events from a file or from a value of a record.** «Open COE on the file …» in the gallery, on the
  artifact tiles, on a chat message and in the record grids; in a saved case with several devices, also on every
  device of the case. The file is followed by its names, by the files with the same content on every device and by
  each device's references to them; a name is not found inside a longer one. «Open COE on a value» follows a field of
  a record, searched as it is. The AI review and a question tell the story of the element device by device, and cite
  a record with no date as such.
- **Chain of Events on several devices: the first communication with a common contact.** Rule R9 links, on each
  device, the first communication with a contact the devices share. It says that this is not proof, and when the
  accounts of a device's owner were not found.
- **Chain of Events from a typed day, or a day and a time.** A new COE starts from a day, or from a day and a time
  with the minutes of «Around (min)» each side, read in the display time zone.
- **Android: modules for seven apps and system stores that had none.** Magisk (the apps granted root, its settings
  and its hide list), Keystore2 (the keys and grants of the system key store), CoverMe, Venmo, Threads from Instagram,
  Private SMS Box and Google Wallet tap and pay. Each was run on a public Android image.

### Changed
- **Android: TextNow, Skout and AllTrails are read by LEXIS modules.** Same artifact names; the vendored modules stay
  as they are. The vendored AllTrails module returned no rows on a build that lacks three columns it reads: the LEXIS
  one reads the columns the database has, decodes the route and track points kept as polylines and adds reviews,
  saved lists, safety sharing, the location fixes of the app log, app sessions and preferences. TextNow reads
  messages, call records, contacts, conversations, group members, blocked contacts, caller names and the
  per-conversation preference files. Skout leaves a sender with no user row empty instead of «(local user)», and a
  last message time of 0 empty instead of 1970. Deleted records are carved.
- **Chain of Events: every event carries all the filled fields of its record.** Rule R6 (the same message on two
  devices) compares the whole text, whatever its line ends, the spaces around it and the form of its accents, and
  pairs two media messages with no caption.

### Fixed
- **A store read with an AI recipe is kept whole in the case.** The AI sees only sample rows to find the recipe;
  LEXIS then reads every row of every table with it, streamed into the case, with no row limit (it was 500,000, and
  100,000 before). Enrich all reads a store kept under data/data and under data/user/0 under both paths: the examiner
  compares the copies. The view shows the first 1,000 rows; Export CSV writes every row.
- **Numbers in one format across a page.** Counts in the views follow Windows' regional settings, as the texts LEXIS
  makes do (a page showed "970,455" beside "1.144.824"); date fields too.
- **An empty date field speaks the interface language.** The date fields (Joint Timeline, COE, filters) showed
  their "Select a date" hint in the language of Windows instead of the one chosen in LEXIS.
- **A renamed device shows its new name in the case overview.** The case's list of devices, open in the overview,
  kept the old name until the overview was opened again.
- **Phone numbers keep their country code.** Two numbers written with a country code are the same number only when
  every digit is equal: two numbers of different countries ending in the same nine digits are no longer merged in
  Common Contacts, the statistics' parties, the contacts matched to a chat, the SIM cards, the accounts, the COE and the
  placeholders sent to an AI model. A number written without a country code joins the international number it ends
  with only when exactly one does; otherwise it stays apart. With no international form, a number written without its
  trunk 0 joins the same number written with it. A WhatsApp account written as bare digits finds the name the app's
  profile gives its number. A case's common contacts compared under the old rule are
  compared again when it is opened; AI placeholders kept from before keep restoring their values.
- **Deleted records: one with text in a numeric column is recovered.** SQLite keeps what it is given, whatever the
  declared type of the column. The carver refused such a record as damaged; it now accepts it where a live row of the
  same table holds text or a blob in that column, in ALEAPP and in iLEAPP. Earlier copies of rows that were rewritten
  now show as deleted records.

## 1.2.16

### Added
- **iPhone: an encrypted backup kept inside an acquisition is read.** A UFED Advanced Logical zip of an older iPhone
  keeps an encrypted backup (iOS 9 and earlier): its files were staged as stored, and the artifacts reading them failed
  («file is not a database», «Invalid file»). The backup is now decrypted while it is staged, with the password typed
  in the processing window (the field is shown for an iPhone zip too) or with the one acquisition tools set when the
  owner set none. The run log says which password opened the backup and how many files were decrypted; the acquisition
  is only read.
- **Summary: the artifacts that failed, each with its error.** The Overview names them («Artifacts that failed»);
  Report, Modules lists them first, with the artifact name and the error the run logged.

### Fixed
- **iPhone on an older iOS: calendar and device names.** Calendar Events, Calendar Birthdays and Calendar List failed
  with «no such column», and Preferences PList on a missing key, on an iOS 6 store. A column or a key the store does
  not have is now empty and named in the run log; a missing name is not evidence that the device had none.

## 1.2.15

### Fixed
- **Android binary XML: a long string no longer stops the file.** A file in Android's binary XML form holding a string
  or a byte array of 32768 bytes or more (a notification channel with a long vibration pattern, for one) was not read at
  all («Negative string length»), and every module reading it lost its rows. The 16-bit lengths are read unsigned, as
  Android writes them.
- **Threema (Android): the databases of older versions are read.** Contacts, messages and groups failed with «no such
  column» on a database older than the current one, so the chats of that device were missing. A column a version does not
  have is now blank. A call is decoded also without a call id and its status is shown by name (Missed, Finished,
  Rejected, Aborted); a file is read by the positions the client writes (name, type, size, caption). New columns show
  what is stored: Posted, Modified, Edited, Deleted, Caption and Message ID for a message, «ID State» for a contact,
  «Created (as stored)» for a group. The notes say what each time is by the client's own definition and what a blank
  one does not prove.

## 1.2.14

### Added
- **Indicators: every analysis is kept and compared with the one before.** Each finished run (indicator files and hash
  sets, root or jailbreak traces, security settings, crypto addresses and wallets, tagging rules) is saved next to the
  report with its time, the LEXIS version, its input files with their SHA-256 and its matches; a run is never changed or
  removed. The view opens with the last run of each kind on its first line; «Run shown» shows any run again without a
  scan; «Only what changed since the previous run» lists what is new and what is no longer found («Change» column). The
  matches of a run made on an earlier report stay listed, but open no record.

### Changed
- **Sharper checks.** STIX2: an indicator is named by its `indicates` relationship, the patterns not understood are
  counted and declared, media are hashed only when the set holds hashes. Crypto: wallets by Android package, iOS bundle
  id, browser extension id and wallet file; a segwit address must carry the checksum of its witness version (Bech32 for
  v0, Bech32m from v1). Security settings: unlocked bootloader, verified boot state, debuggable or insecure build; from
  the file list the certificate authorities added by the user (Android), the configuration profiles and the apps with a
  provisioning profile (iOS). Root and jailbreak: the paths of the current tools (Magisk modules, KernelSU, APatch,
  LSPosed; Procursus, Dopamine, checkra1n, libhooker, Substitute).

## 1.2.13

### Fixed
- **Every file shown has its dates.** A file inside an archive of the extraction (zip, tar, gz) shows the times its
  archive records (the .gz header's time too); a portable case carries the times of its files (the extraction files it
  copies, the sources of its records and its media), so they show without the extraction. When a report is older than
  the times, the Details say first to analyze the extraction again. A medium kept inside a database has no file dates of
  its own.

## 1.2.12

### Changed
- **Hashing every file the modules read is a choice, with its algorithm; the files' times are always recorded.** The
  processing window has «Calculate the hash of every file the modules read (slower)», off by default, and the algorithm:
  MD5, SHA-1 or SHA-256 (both remembered). Hashed or not, the report keeps for every file the modules read the times the
  extraction records, so the Details show them as in 1.2.11. ALEAPP and iLEAPP take `--hash md5|sha1|sha256` (`--hash`
  alone is still SHA-256): SHA-256 goes in `_file_path_list.sha256`, MD5 or SHA-1 in a column of its own name, and
  `_TSV Exports/_Staged files <algorithm>.tsv` is written only when hashing.

## 1.2.11

### Fixed
- **The times of every file a module read come from the analysis report.** LEXIS now runs the LEAPP with `--hash`, so
  the report keeps, for every file the modules read, its SHA-256 and the times the extraction records (tar header, zip
  timestamps, FAT/exFAT entries, the backup's Manifest.db); the Details show them with their source even when the
  extraction is not reachable or the case is portable. Reports made by earlier versions do not have them: analyze the
  extraction again, else the Details read the extraction as before and say so.

## 1.2.10

### Fixed
- **Data by application: each app shows its own data.** When one module reads several apps (WhatsApp and WhatsApp
  Business), each app shows only its own accounts, local backups, chats, contacts and rows, with its own counts and media;
  rows naming no app (an account number) stay under both. The user profile and the log files, which name no app, stay
  whole under both.

## 1.2.9

### Fixed
- **Every file in the Details shows its times**: a photo, video, document or attachment of the report, an AI result and a
  file of the extraction show the creation, modification and access times the extraction records, with their source,
  read from the extraction's file at the same path (or the one file at the same device path and of the same size);
  when they cannot be read the Details say why (extraction not reachable, portable case, file not in the extraction).

## 1.2.8

### Added
- **Chain of Events, P4–P7 and Story.** A COE over several devices of an investigation case (and a joint one per case);
  an AI review of a COE, its reorganization offered as a version to approve, an AI request on a COE and Compare between
  versions; the Story view (people, steps with their technical support, context bands). Selecting a COE in the tree shows
  its summary; the analysis window opens from its button.
- **The Details header shows the picture**, else the initials as the chat list draws them, of the chat, the message's
  sender, the person or the contact shown.

### Changed
- **WhatsApp system messages are named** (LEXIS_WhatsApp): action types and call results from whapa and
  WhatsApp-Chat-Exporter (both readings where they differ, the code kept beside the name), message type 36 with its
  disappearing-messages timer; a code in neither catalog stays "as stored". Seen only in a new run of the report.

### Fixed
- The review of 2026-11-11, Tasks 1–14: AI jobs (remote server confirmation, a failed step stops the analysis, video
  resume, images over 20 MB, resumed jobs, failed reads counted), pseudonymization settings, search (exclusions next to
  "|", dates in the chosen time zone) and the timeline filter (only the artifacts shown, one array, one build).

## 1.2.7

Everything since 1.2.5 (1.2.6 was built on 2026-11-03 without an entry here). The LEAPP modules added or changed in
this version give their rows only in a new run of the report.

### Added
- **Chain of Events (P0–P3).** Investigation cases are saved in format 2 (SQLite): a format 1 file still opens, is converted only with consent and keeps a `.v1.json` copy. Each device has a "Chain of Events" node: a COE anchored on a period or on a record ("Open COE on this…" from an artifact row, a Timeline row, a chat message, or "COE on this period" in the Timeline) collects the dated records in four lanes (Device, Positions, Communications, Media), with a three-tier catalogue of device kinds, groups of close events, a cap per lane with a banner, and the links R1–R5 and R8, each explained in words (R1, R4 and R8 state proximity in time only). Versions are never changed and form a tree (v4a/v4b, v6aa/v6ab): Before/After, tiers, rules, an exclusion with its required reason, a highlight or the time zone each make a new version; opening an older version only shows it. Saved in `_reader_coe.db` beside the report, never in the evidence. One device, no AI, no export yet. Tests: CoeStoreTests, CoeDocumentTests, CoeViewportTests and the P0–P2 suites.
- **MCP server: chats** (`list_chats`, `read_chat`): an AI client reads the chats of a messages artifact as LEXIS shows them, with chat type, quoted message, reactions, edits and the deleted or recovered status of each message.
- **E-mail node.** Beside Chats, an *E-mail* node lists the mail tables of every app (Gmail, Gmail IMAP, HONOR Email,
  K-9, FairEmail, Proton…), recognised by a subject, a date and a sender or recipient, all together and one node per
  app: date, sender, recipient, attachment mark, subject with a preview of the body, folder and account, filtered by
  text and by folder. The selected email opens in the details with its subject as the title, then sender, recipients,
  date, folder, attachments and body, above every field of the record; an HTML body column (Gmail IMAP) is rendered
  as Gmail's was, without scripts or network.
- **Interface in English, Italian, German and French**, chosen in Settings (restart). Dates are shown as 21/06/2026,
  or yyyy-MM-dd if chosen, and kept, sorted and exported as yyyy-MM-dd.
- **Offline maps.** The map runs inside LEXIS (Leaflet) with a background chosen among offline, online and none. The
  *Offline maps* window downloads a country or an area (Protomaps builds through go-pmtiles, size shown before, SHA-256
  checked) or adds PMTiles and MBTiles files; offline is the default, and an area is sent only after a Yes. Overture
  house numbers and places can be added to a map; from zoom 16 the map shows the activities, a click the nearest one.
- **Estimated route on the map's journeys.** A journey line (a record holding a route, drawn dashed and straight)
  offers *Estimated route: by car · on foot · by bicycle* in its popup. The way along the roads is computed on this
  computer by Itinero 1.5.1 on an OpenStreetMap .osm.pbf the examiner chooses (*OSM data…*). Only the journey's area is
  read, and each position goes to the nearest road within 200 m. It is drawn as a solid line beside the straight one,
  labelled with profile, engine, file and data date, distance and time, all estimated, *not the way travelled*. It is
  not saved in the case or the report. Apple Maps Sync stores the request, not the route: no field of
  `ZROUTEREQUESTSTORAGE` holds the way (10 of 10 requests, one iOS extraction).
  Every offline map downloaded now comes with its road data: the Geofabrik extract of its country, or the smallest one
  holding its area, listed in the same confirmations with its size and what download.geofabrik.de learns, kept as
  published, checked against Geofabrik's MD5 and logged in install.log; *Road data…* adds it to a map made before, and
  deleting a map deletes it. A journey uses the road data of the smallest map holding it, else the *OSM data…* file;
  with neither, LEXIS asks: online, a file, or nothing. Online is OSRM of FOSSGIS (routing.openstreetmap.de): the
  positions go rounded to 4 decimals, at most one request a second, the send recorded first with the device's AI sends,
  and the label names the service.
- **A journey opens in the maps app it comes from.** The line of a *Google Maps Directions* journey (ALEAPP) offers
  "Open in Google Maps (its own route today)", and that of a *Maps Sync* journey (iLEAPP) the same for Apple Maps,
  by car, on foot or by bicycle. The app is known by the artifact's module and name, never from a URL in the
  evidence. Before each opening LEXIS asks (No is the default), naming the host, the positions sent rounded to 4
  decimals and those left out (Apple Maps opens a route between the first and the last position only), that the
  service computes its own route today and not the one recorded on the device, and that the default browser keeps
  the address. The send is recorded with the device's AI sends first; nothing opens when it cannot be recorded.
- **WhatsApp backups analysed like the app** (Android, WhatsApp and WhatsApp Business). Each decrypted local backup
  gets every artifact that reads `msgstore.db`, as a twin *WhatsApp Backups - …*: the four message artifacts, with
  *In Active Database* and *Chat In Active Database*, and Call Logs, Group Details, Channels, Reactions, Message Edit
  Records, Revoked Messages, Polls, Message Receipts, System Events, Contact Cards and View Once Media, read on the
  whole backup. Contacts and User Profile have no twin, because a backup holds neither `wa.db` nor the preferences.
  *Backup* names the backup in full: app (package), account, file name, newest message in UTC, *no message* or
  *not decrypted*. In the tree, *Local backups* sits at the app level beside the accounts. It holds the list of
  backups, then one node per backup with its own Chats, Calls, Contacts, Media and Other Analysis. Every key file
  found at its default path is tried on every backup. On one real extraction (counts only): 24 backups, 3
  decrypted, and each of those 3 gave rows in every twin whose live artifact has rows.
- **Media of each app.** In *Data by application*, an app that holds files of the report gets a *Media* node: the
  gallery of the files in its data folders (the Android package folder; on iOS the container whose GUID the report's
  app lists map to the app, an app group or extension counting as its app, or an iTunes backup's AppDomain) and of the
  files its own artifacts list. *Whole extraction* adds the files of those folders the report has no copy of. The
  gallery's App picker uses the same attribution, so iOS files in an app's container now carry the app's name. On one
  iPhone (counts only): 3,300 of the 3,316 media files in app containers went to 17 apps; WeChat (com.tencent.xin)
  showed its 983 report files, and *Whole extraction* added 1,828.
- **WeChat on iOS: media and conversations** (iLEAPP, *WeChat - Messages*). Each message carries the file WeChat
  keeps for it (*Attachment File*, *Attachment Files*), linked only by the chat folder (the message table's name) and
  the file number (the row's MesLocalID); *Chat Type* and *Chat Table* columns, and the conversation view, with Des 0
  shown as sent. *WeChat - Media Files* lists every such file with the row it belongs to, or why it has none. On one
  iPhone (counts only): 902 of 2,857 messages carry a file, 973 of 983 files have a live row, the other 10 are audio
  files with no row. SILK audio and WeChat's own picture format (wxgf) are not converted.
- **Get address.** For record grids, chats, gallery, media, derived places, zones and the map's right-click: the
  address of a position, offline first (offline map, Overture house numbers, CAP from GeoNames), from Nominatim only
  after a Yes (at most 100 positions, one a second, logged with the AI sends). Addresses are kept in `_reader_geo.db`
  and appear in the grid, the details, the marker labels, the exports and the chat pages; a picture's EXIF GPS counts
  as a position.
- **Communications by application and account** (was *Chats*). One node per app, then its accounts, each with
  *Chats* (by type: Private, Group, Channel, Status; deleted and recovered), *Calls*, *Contacts*, *Media* (the gallery
  of the account's chats) and *Other Analysis*, sorted by the same macro categories as Analyzed Data; tables without
  an account column are listed whole at app level, so no record drops out of the tree. The chat list shows the
  chat's picture (WhatsApp profile photo, also for the chats of the backups, else the contact's, else initials; the
  chat details and each participant show the photo's record), the participants by name, attachments
  and a status icon; Chat ID, Source, Recovered and Last text start hidden (a header's *Show all columns*). An account
  is titled by its name with its ID (Telegram: its own user ID); one whose number was not found says why:
  *com.whatsapp (number not found: app preferences not in the extraction)*.
- **WhatsApp (Android): Account Identification and Profile Photos.** One row per app install with the account, where
  its number comes from (cc and ph, `registration_jid`, the number typed at registration), the push name and,
  when none holds it, the reason. Profile photos per JID (contact, group, channel, own), from the app's `files/Avatars`
  folder. Tested on five Android extractions (the HONOR WhatsApp Business account now found from the number
  typed at registration).
- **Data by application.** Every app by package or bundle ID, titled *Name (package)* and grouped by its recorded
  origin: installed by the user, preinstalled (by partition), system (APEX modules included, from their recorded
  `.apex` path) and not installed (traces only); shared user IDs (`android.uid.system`…) are not apps. Each app has a
  summary of installation, usage, storage and permissions, every value with its source, then its user data and
  technical data, Netstats traffic included.
- **Deleted and recovered chats.** Messages and chats carved from the free space of the apps' databases come back in
  their chats, marked by Record Status (Deleted, Edited, Chat deleted…), with the earlier texts of an edited message
  and how each was recovered (Recovered Via, reliability tier). Records no table can claim are listed in
  *<app> - Unattributed Carved Records*.
- **AI.** Hourglass on the records and files a job (or OCR) is working on; AI·1/AI·G column, filter and stars; videos
  in summaries and analyses; translations kept with the records, written by the examiner and optionally printed in
  reports; a result exported as HTML, Word or PDF with numbered sources; pseudonymization of what leaves for each
  server, the Claude CLI and MCP, with pictures, frames and voices named and confirmed first.
- **Documents**: DOC, DOCX and ODT shown, indexed and with their properties in the details.
- **Indicators**: privileged app roles, device admins, a global proxy, apps installed from outside a store, iOS
  shutdown.log processes.
- **SQLite reader: saved queries**, built in plus the examiner's `sqlite_queries.json`, offered only when their tables
  exist (the first: Apple Health, every sample).
- **Analysis modules** (right-click on a node): the first unlocks the calculator vaults, writing what it decrypts
  beside the case, never into the LEAPP report.
- **New Android modules (ALEAPP)**, each tested on real extractions where one held the app:
  - *ColorOS Gallery* (OPPO, OnePlus): media with recycle bin and original path, face groups, memories, searches.
  - *HONOR - Media Library (Gallery)*: now also read from `com.hihonor.photos` (the standard module found nothing on
    a HONOR device), every database holding the table, and *HONOR - Gallery Photo Interactions* (visits, edits,
    shares, zooms per photo).
  - *HeyTap Browser* (history, bookmarks, searches), *ColorOS Calculator* (history), *ColorOS File Manager* (recent
    files, open times, searches, labels, recycle bin), *OPPO Documents* (recent, operations, reading positions,
    recycle bin).
  - *HONOR Email* (messages, accounts, recipients), *HONOR - Video Editor Projects*, *HONOR HiView events* with their
    summary, *Device Usage from logcat* with screen sessions (also from logcat files inside zips in the vendor log
    folders, as on the OPPO A79 5G).
  - Calculator vault readers (Calculator+, Secret Calculator Photo Vault, Locked Secret Calculator Vault).
  - *Gmail - App Emails* (LEXIS copy): From, every To, Cc and Bcc, Reply To, folder, labels and read state.
- **WhatsApp messages carry their replies, reactions and system events** (Quoted Sender, Quoted Message, Reactions;
  system rows say "System event, action type N (as stored)"). The chat bubble shows the quote, the reactions with who
  reacted, the edit and the deletion; the chat page exports them too. Reactions, edits and deletions keep their own
  tables as before. On iOS (iLEAPP) the quote comes from field 5 of the reply's ZMETADATA and the reactions from
  field 7 of ZRECEIPTINFO; tested on synthetic databases only, as the real iOS sample held neither.
- **E-mail by account.** Under each mail app, one node per account with its own e-mails.
- **New iOS data (iLEAPP)**: Bundle ID by App Container; keychain artifacts read the keychain the examiner supplies
  when the extraction has none; Find My items, devices and groups decrypted with the keychain key.
- **Routes on the map.** A record that holds a start and an end (Google Maps directions From/To, WhatsApp live location
  Starting/Final, Apple Maps journeys) is drawn as a dashed line between its positions in route order, the straight
  line, not the way travelled; each marker says which point of the route it is. *Maps Sync* (LEXIS copy, iLEAPP)
  gains Journey Waypoints and Journey From/To latitude and longitude, read from the route request: on one iPhone, 10
  journeys of 10 with both positions.

### Changed
- **ALEAPP and iLEAPP updated** (ALEAPP 1af97720, iLEAPP ed0ba1a8), with the reader's columns for their new versions.
  LEAPP modules LEXIS changes are LEXIS copies with the same key, which credit their original authors and add ours.
- **Tables of a different app version are read.** A column an older version lacks is left empty instead of losing the
  artifact (OPPO A72 gallery: 514 rows, none before); positions stored as 0 or NaN are left empty.
- **Carving reads the freelist and the pages of decrypted SQLCipher copies** (reserved bytes left out).
- **Copies of extraction files are deleted when the case closes** and swept at start; engine folders of other builds
  and interrupted unpacks too. A link is removed as a link, never followed.
- **Extraction window locked while a run is in progress**; the log reaches the reader as it is written.

### Fixed
- **Estimated route at once for the journeys of an open report.** Each new area took about 3 minutes, read from the
  road file on request. When a report opens, or the offline maps or the *OSM data…* file change, LEXIS now builds in
  the background (one low-priority thread, one build at a time) one file per road file with the roads of the boxes
  of all the report's journeys: the ways crossing a box kept whole, with their turn restrictions and bicycle routes.
  It is kept in `_reader_routes\` beside the report (or under `%LOCALAPPDATA%\AleappReader\routes\`), named by a key
  of the road file, the format, the engine, the profiles and the boxes. A journey it covers is computed at once; any
  other is read on request as before. A line under the map's information says whether the road data are being
  prepared, ready or not prepared and why; `build.log` beside them records each build without positions. Closing
  the report cancels its build. A route on the built file can differ from one computed on its own area: both are
  the engine's estimates. Tests: synthetic road file and report only (`JourneyRoadsTests`, `EstimatedRoutesTests`).
- **Google Maps Directions: start and destination** (ALEAPP, `LEXIS_GoogleMapsGmm`, same key as the standard
  `get_googleMapsGmm`, which stays as upstream). The standard module took the destination only from the URL's last
  `!1d`/`!2d` values and read the URL's length from the byte before it (the protobuf tag), so each URL carried bytes of
  the next field. Now the URL is read as a protobuf string field (a string field tag, then its own length, then UTF-8
  text without control characters; any other `/dir/` is counted in the log), Latitude and Longitude are the first
  coordinate pair of the `/dir/` path and To Latitude and To Longitude the last (the path ends at `?`, `@` or a segment
  with `=`; else the last `!2d`/`!1d`, as before), the waypoints between them are in Via, the same URL in several
  records of one type is one row with Copies and Row IDs, and a Source File column names the file. On the map a
  journey line joins start and destination. Real check (two Android devices, counts only): one device 5 rows
  without destination → 1 row with both (5 copies), the other 1 → 1 with both. Tests:
  `test_lexis_google_maps_gmm.py`.
- **Times of the extraction's files**: the File system view, and an extraction file in the Gallery, showed path, size
  and the artifacts that read it, never its times. The details now list the times the extraction records, each with
  its source: a zip's Info-ZIP extended timestamp or NTFS times (modified, accessed, created, UTC), else its MS-DOS
  time, shown without a zone; a tar header (modified, and accessed, changed or created when PAX or GNU records
  them); a backup's Manifest.db (modified, created, status changed). A plain folder gives the modification time of
  the file on this computer, said so, never the copy's creation time; a portable case gives none, since its zip
  holds the time it was written. Real check, one UFED full file system zip: 226,586 files, all three times on
  every one, central directory read in 0.2 s.
- **iPhone parsing stopped at the start** (`ImportError: ChaCha20_Poly1305`, LEXIS_FindMyItems): the bundled iLEAPP
  and ALEAPP did not carry what the LEXIS modules import, because the build named only the standard artifacts as
  imports to follow. It now names the `lexis_artifacts` modules too.
- **Device overview, wipes and setup**: the Device tab shows the records of each artifact about boots, resets, setup and
  activation (up to 50 each, values as stored), not only a link to it, and includes the artifacts of the Wipe & Setup
  category whose name says none of those words. The overview card no longer leaves out an artifact without a date in any
  row (Setup Flags): it shows its first rows.
- **WhatsApp call messages** (Android) were empty bubbles, *Type 90 · no text in the report*: they now read *Call* and
  say voice or video, the duration and the call result as stored (not decoded), from `call_log`; a call whose record
  WhatsApp has since removed from `call_log` says so. A call in `call_log` that no message points to is added to its
  chat as a call row.
- **WhatsApp account shown as `com.whatsapp`** (Android): when the preferences hold no `cc` and `ph`, the number is
  taken from `registration_jid` in `reg_prefs.xml` (equal to them on every image where both are kept).
- **Chats, Backups shown twice** (WhatsApp): the backup list is now inside the Backups node. An account without a name
  in its messages takes it from the app's own profile: *Name (+number)*.
- **Chats**: a log with an execution-thread column (Outlook - App Version History) is no longer shown as a chat; a
  bare *Thread* column makes a chat only with a sender or direction column. A mail table is never read as a chat.
- **No second chat from a table of the same database** (WhatsApp - Message Receipts Per Recipient and System Events on Android, WhatsApp iOS - Group Events): a table with no declared chat view is not read as a chat when a declared chat of its category shows the same database; it opens as a table. The iOS Group Events rows are 1:1 messages (@lid), not groups.
- **Chats without a sender name** (WhatsApp iOS - Group Events): the bubble shows the sender's recorded identifier
  (*Sender ID*, *From ID*, *From JID*) when the table has no sender name column.
- **Android modules that opened no database on Windows** (path converted twice): CapCut, Hinge, NordVPN, PayPal,
  Revolut, Threads, Vinted, Yahoo Mail.
- **Browser artifacts (mister_skinnylegs)**: one unreadable cache file no longer drops the whole profile's cache.
- **WebKit Cache Records** no longer fails whole on a misread record.
- **Gallery › Whole extraction** always lists the report's media and adds only the extraction's files the report has
  none of; a media file's details name its file, and an embedded one says it was derived from the device file.
- **OCR** of a chat bubble's images works offline whatever the AI state; a portable case's pictures are read from its
  zip, and a damaged entry stops the batch with its reason.
- **Chats**: a message whose attachment the report does not hold shows what its record names.
- **Pictures** are decoded within a pixel budget and read from streams that cannot seek (zip, tar.gz, encrypted backups)
  through their first 64 MB; vector tiles, PMTiles directories and their caches have limits.
- **AI window**: Close and X close it and bring LEXIS back.

## 1.2.5

### Added
- **Search results as a table.** One row per record found: category, artifact, date, app, device, the column it was
  found in and its text. Narrow the results by text, by any column's ▾ (date between, contains…) and by the values
  on the right with their counts; double-click opens the record. The search covers the categories checked, by
  default the one selected in the tree.
- **Search in file contents and AI results.** *Search in* adds the text inside the extraction's files (PDF pages,
  Word, Excel, PowerPoint and OpenDocument files, SQLite rows, property lists, text, JSON and XML; databases without
  a name are recognised by their content) and the AI results (translations, analyses, descriptions). The first search
  reads the files and keeps their text in `_reader_text.db`, beside the tags: later searches and sessions do not read
  them again. A PDF whose pages are only images is listed as *Needs OCR*. Double-click opens a database in the SQLite
  reader, a picture, video or PDF in its viewer.
- **Media viewer.** Double-click a file in the Media Gallery (or a picture in a chat): a picture to zoom (wheel,
  buttons, double-click) and drag, a video or audio with its player, a PDF in the sandboxed viewer, beside its details.
  Any other file opens in its default program, as a read-only copy; programs, scripts and shortcuts are only shown in the folder.
- **Accounts Overview.** A table with one row per account of each app or service, merged from the artifacts that
  record it: name, username, phone, e-mail, UID, services. Select a row for every value in the details, each with the
  artifact and column it came from (installation source, date of birth, about…); a derived value (a number with its
  country code, a WhatsApp JID) says so. The picture comes from the extraction when it is there (WeChat avatars,
  WhatsApp `me.jpg`); a picture held online is shown as its address and never fetched. An account in another Android
  user's files says which user. The table opens with *User Accounts & Details* above its artifacts, and in the Case
  Summary's *Owner & accounts* tab. Android and iOS: on iOS the Apple IDs (with their services, and the DSID that
  bought or installed the apps), Telegram's own profile, and the account WhatsApp and Telegram chats belong to.
- **WhatsApp (iOS) own account.** *WhatsApp* artifacts now record the account's own JID and name (from WhatsApp's
  preferences) instead of the app container. Needs a new run of the report.
- **Sent / received history in the Gallery.** A file selected in the Gallery lists every chat message it was sent or
  received in: when, the app, the chat (group or private), who it went to or came from. A click opens the message in
  its table. Files holding the same bytes (a picture forwarded, saved or received again) lend each other their
  messages, marked "same content, other file". The *Sent* and *Received* filters now keep a file when any of its
  messages went that way, not only the earliest.
- **Telegram (iOS) chats by account.** *Telegram Messages* now records the account each message belongs to (its user
  id, as *Telegram Accounts* reports it) and names it by its username, else its phone number, else its name; LEXIS
  shows the account level under Telegram. Needs a new run of the report.
- **Video analysis with the AI.** Right-click a video (Gallery, artifact tiles, Extraction Files) or the AI window:
  frames taken by LEXIS's ffmpeg every N % of the duration (default 10 %) or every N seconds, at most 30 by default,
  each described by the video model (the vision model unless one is set), and the audio track transcribed; the result
  is a timeline of what is seen and said, with the SHA-256 of each frame sent. Settings in AI settings › Video. LEXIS's
  ffmpeg now also decodes H.264, HEVC, MPEG-4, H.263, VP8, VP9 and MJPEG (6 MB).
- **Camera and Screenshots in the Gallery's origin filter.** On Android a file is from the camera in `DCIM/Camera` or a
  camera folder such as `DCIM/100ANDRO`, and a screenshot or screen recording in a Screenshots or screen-recording folder
  or under the name the system gives it (`Screenshot_…`, `Screen_Recording_…`). On iOS the camera roll keeps both in
  `DCIM/1xxAPPLE`, so there iLEAPP's Photos.sqlite artifacts decide (kind subtype screenshot or screen recording,
  detected screenshot, imported by the back or front camera); without them the status line says so.
- **Documents node** beside Media Gallery: the extraction's PDF, Office, OpenDocument, RTF and iWork files, typed from
  their first bytes when it opens (so one saved without an extension is found too), with the artifacts that read them.
- **Details in tabs.** *Details*, then *Text Extraction* (text read from the file, part by part, with its method and
  any AI translation under it, marked out of date when the text changes) and *AI Analysis* (an AI summary of all the
  item's analyses, written after each one or on *Update*, then every analysis by kind); the two show only when they
  have content. An analysis can be corrected or excluded by the examiner: the model's text is kept, nothing is deleted.
- **Explain on a record explains that record**: what it is, then each value it holds and what it means; the result
  shows in the record's *AI Analysis* tab.
- **The AI offers what fits the artifact**: Translate only for text people wrote (messages, emails, notes, calendar,
  posts, searches), Summarize for those, calls, locations, web history or several artifacts together; Explain always.
- **whisper.cpp setup.** AI settings › whisper.cpp › *Set up* installs whisper.cpp (CPU, OpenBLAS or, with an NVIDIA
  card, CUDA) from its GitHub releases and the models chosen from Hugging Face, after a confirmation; each file is kept
  only if its SHA-256 is the published one, and `install.log` records what came from where. It also adds and deletes
  models. Not bundled with LEXIS. When a step fails it says which and why, and how to install by hand.
- **Opus, AMR, M4A and MP3 audio transcribed without installing ffmpeg.** LEXIS carries its own ffmpeg (2 MB,
  decoders only, LGPL, built from FFmpeg 9.0.2 by `tools/ffmpeg/build.sh`) to convert them for whisper.cpp.
- **Parallel requests.** AI settings › *Parallel requests* (default 1) sends that many requests at once for images,
  audio, the thematic review, the complete analysis's reading, Explain and questions. Summaries and translations stay
  in order, each step carrying the one before.
- **AI on right-click wherever data is shown.** Any field of the details: *Explain with the AI*, the other fields going
  with it as context. Extraction Files: describe and OCR or classify an image, transcribe audio, or explain any file
  from its content or hex. Chat list: the AI on the whole chat, read in full, with its media and its data.
- **AI window by kind of work.** *The data shown* (explain it), *Read the records* (summarise, explain, translate),
  *Search the records* (question, thematic review), images, audio; the results can be shown one kind at a time.
- **OCR, offline, with the engine chosen each time.** Right-click a picture or a PDF (Extraction Files, Gallery,
  Search results) › *Read the text (OCR)*: Tesseract, carried by LEXIS (12 languages, chosen in Settings), or the OCR
  built into Windows; the AI's *Describe and read the text* stays in the AI menu. A scanned PDF's pages are read from
  their images, within the size and page limits set in Settings. The text is kept in the case's text base: Search
  finds it and the file's details show it. Tesseract needs no Visual C++ install: its runtime comes with LEXIS.

### Changed
- **Accounts in short, cleaner.** The device's own users (owner, Secure Folder) are no longer listed as accounts, nor
  the accounts an app keeps for itself under its own name or label (Meet, WhatsApp, a bank's name); Chrome's saved
  logins go with the other sites; the Samsung account and the phone's mail app are named as such; long cells wrap.
- **MCP server: the model lists the case's artifacts first** instead of asking the user which ones to read.
- **Chats start collapsed.** The *Chats* node lists the apps; an app opens on its accounts only when clicked.
- **An account no record identifies is "Unidentified Account"** in the chat tree (was "(no account recorded)"); an
  account known only by its name or only by its id is shown by that alone.
- **Engines for each job.** AI settings list Ollama, LM Studio, the Claude CLI and whisper.cpp as engines; each job
  offers every engine that can do it, with where it runs. Choosing the Claude CLI for a job is the permission (the
  separate checkbox is gone); *Ask Claude* is available when it does the text job. Transcription defaults to whisper.cpp,
  and can be any other engine or endpoint; with whisper.cpp chosen, *Set up / models…* sits beside the job.
- **Audio that cannot be transcribed is said, not skipped silently.** When whisper.cpp is not set up or the model chosen
  for audio runs chat only, the analysis says so and asks whether to continue without the audio files; the result
  records them as not transcribed and why.
- **AI functions follow the jobs that have a model.** Text functions need a text model, image ones a vision model,
  transcription an audio engine; without one their buttons and menu items are off. AI on with no job set is not saved.
- **Summaries are summaries, and cover the media.** Overview, subjects, media and people, each point citing all its
  records; long chats are folded step by step instead of retold. Pictures and audio not read yet are offered to read
  first; what the AI read in a message's files goes with that message. A chat's summary opens with the chat's own
  data (name, type and ID, app, device account, participants, the messages summarised), from the case, not the AI.

### Fixed
- **Gallery: the AI read only the first of several files found in the extraction only**, and cited them all alike;
  each now has its own id, from its path.
- **SILK voice messages are transcribed from their decoded WAV** (the one kept in `_reader_audio`), not their raw
  bytes; the log records the SHA-256 of both.
- **Gallery › Whole extraction: Sent and Received found nothing**; files now carry the messages that name them, iOS
  backups included (their domains read as the paths iLEAPP records).
- **AI corrections and exclusions** now apply in the grid's translations and the chats' media notes too, not only in
  the details' *AI Analysis* tab; a record no longer shows an attachment's summary as its own.
- **Video analysis**: a video with no readable duration gets one frame and its audio; the audio of videos over an hour
  is not sent; the count says how many were analyzed; its temporary frames are deleted with retries.
- **Documents** is one list of all the documents, with a Name column; the Files toolbar is in labelled rows.
- **Security review fixes.** whisper.cpp setup accepts only build files under the project's own GitHub release URL,
  stops a download that grows past its published size, and refuses a folder whose `bin` it did not install (instead of
  replacing it). ffmpeg is LEXIS's own, the one beside whisper-cli or an `ffmpeg.exe` on PATH, never a script; the
  file extension passed on is checked. ffmpeg, whisper-cli and the Claude CLI stop after a time limit (10 minutes
  for ffmpeg, 3 hours for whisper-cli, 2 hours for one Claude CLI request); a video that stalls ffmpeg stops at the
  first frame. Temporary frames, audio and prompts are deleted when a job ends; what cannot be deleted then is said,
  and removed at the next start when no other LEXIS is running. OCR skips pictures declaring more than 80 million
  pixels (GIFs included) and reads a scanned PDF one page at a time, saying how many images it skipped.
  Translate and Write summary in the details refuse to run when the AI is off.

## 1.2.4

### Added
- **Case Summary says whether LEXIS or ALEAPP/iLEAPP made the report.** *Parsed by* reads "LEXIS (ALEAPP 3.4.0 with
  the LEXIS modules)" or "ALEAPP 3.4.0". LEXIS now writes `processed_with: LEXIS` in the report's parser info; an older
  report counts as LEXIS when it lists a `LEXIS_*` module.
- **Private and group chats told apart in the chat list.** A *Type* column (Private / Group), filterable like the
  others, and a picker *All chats / Private / Group* beside the account picker. A chat is a group when its ID is a
  group ID (`@g.us`, `@chatroom`) or more than one person other than the local account wrote in it; a group with
  another kind of ID where only one other person wrote shows as private. The case statistics use the same rule.
- **The user's account in every chat list.** The *Account* column now shows whenever the user's side is known: the
  local account, else the sender of the sent messages. Blank when neither is recorded.
- **WeChat voice messages playable (SILK audio).** WeChat stores voice messages as SILK v3
  audio under an `.amr` name; they are encoded, not encrypted. The player now recognises
  SILK by its content and decodes it with the SILK SDK (`silk.dll`, built from source by
  `tools/silk/build.cmd`) into a WAV, kept in `_reader_audio/<SHA-256 of the original>.wav`
  beside the case (else in `%LOCALAPPDATA%\AleappReader\audio`) with an `index.tsv`. The
  first play decodes, later plays reuse the WAV; the original is only read. A note under the
  player says the audio was converted, with the SHA-256 on hover. A portable case carries
  the decoded audio of the voice messages it contains.

### Fixed
- **Case Summary failed with "Sequence contains no matching element"** when *Use navigation group tabs* was on
  (and the single navigation tab off): a case's or a device's summary belongs to no group and now opens in a tab of
  its own.
- **WeChat chats: a voice message shows its file and a player (Android).** `wechat_messages`
  now also checks the voice file a voice row resolves to into *Media*, so the chat bubble
  shows the file name and the player under "Voice message". Applies to extractions processed
  again with this version.

## 1.2.3

### Added
- **Case Summary: overview and detail tabs.** The tabs are now Overview, Device, SIM cards,
  Owner & accounts, Users and Report. The Overview cards have *Details →* links to their
  tab, a new *Owner and accounts* card, and the SIM count. *Device* opens with fixed groups
  (Common info, Device, Settings) read from Build, settingsSecure, Settings Global and
  Persistent Properties, else from the device information; where a value was read from
  shows on hover, and a value that differs between Android users is given per user.
  *SIM cards* shows one card per SIM with MCC (from the IMSI), MNC and country where a
  source stores them. *Users* is a table of the Android users and profiles.
- **siminfo: MCC and MNC (Android).** Two columns added as telephony.db stores them
  (`mcc_string`/`mnc_string`, else `mcc`/`mnc`), blank where the database has neither.
- **Keyword lists from a file in the advanced search, in any language.** *Load list…* reads
  a text file with one keyword per line, each line also split on a separator (default
  `,`; `\t` for a tab, empty for lines only). A line starting with `# ` is a comment, so
  hashtags stay keywords. The encoding is detected (BOM, then UTF-8, then the system code
  page, e.g. GBK) and shown with the count. Keywords with spaces are searched as phrases.
  Whole words now work on Chinese, Japanese, Thai and similar scripts (no word boundary is
  forced next to them), and plain searches ignore case for Cyrillic, Greek and accented
  letters too, not only A–Z.
- **WhatsApp message types named, and what a row without text was (Android).** The message
  tables now name the types they showed as numbers: contact card, GIF, sticker, deleted for
  everyone, deleted by admin, view once, poll and album. Labels come from third-party
  catalogs, cited as such. A new *Content* column, right after *Message Type*, says what
  the row was:
  - deleted for everyone or by an admin (who, and when);
  - view once;
  - the poll's options and vote totals;
  - the name and numbers of a contact card;
  - edited (and when).

  The chat bubble of a message without text shows the same. This applies to active
  messages, backup messages and carved messages. *Message* still holds the stored text.
- **WhatsApp - Contact Cards** and **WhatsApp - View Once Media** (Android): one row per
  shared vCard (name, numbers, chat, sender, time) and per view-once picture, video or voice
  message.
- **Signal (Android): edits, deletions, mentions and stories.** *Signal - Messages* gets
  *Edit* (which revision a row is), *Deleted By* (read from `deleted_by`, which newer
  Signal versions use instead of `remote_deleted`), *Mentions*, *Mentions Me* and *Story*.
  New tables: *Signal - Message Edits* (every revision of an edited message, the current
  one marked) and *Signal - Stories* (with reply counts). Older Signal databases without
  these columns leave them blank.
- **Recovery Apps - Captured Messages (Android).** "Recover deleted messages" and
  notification log apps (WAMR, Notisave, WhatsRemoved+ and others) keep a copy of each
  messaging notification, so a message deleted in WhatsApp can survive there. Five
  open-source formats are read exactly. In the other listed apps a generic detector reads
  tables shaped like captured notifications; its rows say *Heuristic* and name the table
  and columns read. Times stored as local text are kept as stored. Apps outside the list
  are never read.
- **Session - Messages (Android).** Session messages (sms and mms), decrypted with the key
  from `secrets.json` when the extraction carries an entry for `network.loki.messenger`.
  The SQLCipher settings of each Session version are tried, and one is used only when its
  HMAC verifies. Columns cover direction, deleted messages, group and timer events,
  attachment count and quotes. Without the key nothing is decrypted and the log says why.

### Fixed
- **SQLite reader: the decoded cell panel stayed empty.** It now follows the selected cell
  as well as the current one, so a click or the keyboard both fill it.
- **SQLite reader: carved rows of all tables showed NULL in Values.** The decoded panel now
  gets the row's column=value pairs.
- **Chat date filter found nothing.** The From/To filter of a chat read the shown time back
  as text, which fails on the "(UTC+01:00)" suffix, so every message was dropped. It now
  compares the stored time, in the display time zone.
- **WeChat calls showed "voip_content_voice".** A call row whose content is only that string
  now shows the text the app shows ("对方已取消", "通话时长 01:36"), read from the row's
  lvbuffer, in WeChat - Messages and in the Call Summary of WeChat - Calls. Content (as
  stored) keeps the raw value.

## 1.2.2

### Added
- **WhatsApp backups (Android).** `LEXIS_WhatsApp` finds `msgstore*.db.crypt12/14/15` in the
  WhatsApp and WhatsApp Business `Databases` folders and decrypts them with the key files in
  the extraction (`files/key`, `files/encrypted_backup.key`). A backup is decrypted only when
  the result is an SQLite database; the GCM tag is checked and reported. New artifacts:
  *WhatsApp Backups* (one row per backup, with the reason when it could not be decrypted) and
  *WhatsApp Backups - One To One / Group Messages* (every backup message, split per backup).
  The evidence is never written: decrypted copies go to the report folder.
- **Deleted WhatsApp messages from backups.** A message that is in a backup but not in the
  active database, nor in a newer backup, is added once to the WhatsApp message tables with a
  `Recovered` column naming the backup. A message is never called deleted on a weak match.
- **WhatsApp Business beside WhatsApp, Android and iOS.** Every WhatsApp artifact now runs
  once per app (and per Android user), with `Account ID` and `App` columns. Before, Business
  was read only when WhatsApp was absent.
- **`lexis_artifacts` folder in iLEAPP**, loaded the same way as in ALEAPP.
- **Deleted messages recovered by carving, Android and iOS.** The SQLite databases of the
  messaging apps with a chat view (SMS, Messenger, Viber, Telegram, Signal iOS, WhatsApp and
  many more) are carved: older page versions in the database and its write-ahead log, and the
  free space of its pages. A record is added only when the active database no longer holds it
  (by row id and by every unique key; edits are not deletions), read with the app's own query,
  once, with `Recovered` giving its reliability (high, medium, low). WhatsApp messages a
  backup already gave are not repeated.
- **Recovered records are marked.** A row whose `Recovered` / `Recovered From` column is set,
  or whose `In Active Database` reads No, shows a red restore icon in the grid and in the chat
  table, a red border and a "Recovered (deleted)" line on its chat bubble, and a dashed
  outline with the reason in the HTML chat export. Chats split per backup as they do per
  account.
- **SIM history in the case overview.** The *SIM cards* tab lists every SIM card recorded,
  one row per ICCID (else per IMSI, else per number), with number, IMSI, carrier, slot, the
  first and last date a source records and every source. Merged from the device information,
  Android `siminfo`, Google Constellation and iOS subscriber info. `siminfo` now also shows
  among the SIM artifacts.
- **SMS split per SIM card.** Android SMS and MMS get `SIM`, `SIM Name`, `SIM ICCID` and
  `SIM Sub ID`: the `siminfo` row of `telephony.db` that the message's `sub_id` names. They
  stay blank when the link is missing or ambiguous. iOS Messages split by
  `Destination Caller ID`, the own number or address used. The chats split per SIM as they
  do per account.
- **Account in every chat list.** In *Analyzed Data* the chat list of an artifact with local
  accounts (accounts, SIMs, backups) has an *Account* column and an account picker. The open
  chat names its account.
- **Chat view for SMS Backup and Restore and recovered SMS records** (ALEAPP).

### Fixed
- **WeChat: accounts encrypted with another IMEI now open.** An account database is keyed
  with the IMEI WeChat read when the account was set up. When the stored IMEI and the
  fallback value do not open it, `LEXIS_WeChatMultiAccount` also tries the IMEIs WeChat keeps
  in `CompatibleInfo.cfg` and `systemInfo.cfg` and in its preferences. Every key is derived
  from data in the extraction and tried; none is guessed.

## 1.2.1

### Added
- **WeChat: every account on the device, not only the signed-in one.** ALEAPP used to open
  only the WeChat database of the account whose uin was in the app preferences, normally
  the one currently signed in. The other accounts' databases were skipped. The new module
  `LEXIS_WeChatMultiAccount` also reads each account's uin from the `cdninfo` caches in that
  account's own folder, and checks it against the folder name before using it. Messages,
  contacts, calls, payments, locations, Moments and group members of every account with a
  database now appear in the same WeChat tables, one table per artifact, told apart by the
  Account ID column. HTML, TSV, timeline and LAVA outputs are unchanged in structure.
- **`lexis_artifacts` folder in ALEAPP.** LEXIS improvements to ALEAPP live as
  `LEXIS_<Name>.py` modules in `scripts/lexis_artifacts/`. ALEAPP loads them after its own
  artifacts. A LEXIS module that declares a standard artifact replaces it, so no data is
  reported twice. The original modules are left untouched.

### Fixed
- **No false "still running" prompt when an extraction finishes.** The extraction window
  closed itself while the run was still flagged as in progress, so it asked whether to stop
  ALEAPP even though parsing had completed. It now closes straight to the report. The prompt,
  shown only if you close the window during a run, names the tool in use (ALEAPP or iLEAPP).
