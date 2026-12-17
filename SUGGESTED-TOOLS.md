# Suggested open-source forensic tools

Open-source tools that work well next to LEXIS, mainly in the acquisition phase. They are
separate projects, under their own licenses: LEXIS does not include them, and is not
affiliated with or endorsed by them.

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

Suggested because they complement LEXIS in the acquisition phase: LEXIS remains the analysis
layer for the material they collect. To suggest a tool: [info@gk-forensics.com](mailto:info@gk-forensics.com).