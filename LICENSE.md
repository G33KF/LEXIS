# LEXIS License

> **In short:** Anyone may use LEXIS for any purpose, including paid consulting, expert reports, and fee-based forensic work — you charge for your work, never for LEXIS. Nobody may sell or charge for LEXIS itself without the rights holder's written permission. Anything conveyed that is based on LEXIS must stay open, source included, under GPL-3.0. The reserved modules are not published in the repository: they are given only on request, after a check, encrypted with a key of their own and marked with the holder's name. They remain attributed to LEXIS for copyright; whoever republishes them must indicate the license they were released under and assumes responsibility.

**Version:** 2.1 — 10 December 2026  
**Rights holder:** gk-forensics (author G33KF), "the rights holder"

---

## How to Read This File

This license is organised by type, in three layers:

* **Layer 1 (MIT):** The parts of the project that are MIT-licensed keep their own MIT license. This file lists them and does not relicense them.
* **Layer 2 (GPL-3.0):** The parts that are LEXIS are licensed under the standard GNU General Public License, version 3, incorporated herein by reference (<https://www.gnu.org/licenses/gpl-3.0.txt>). This file lists them.
* **Layer 3 (Custom clauses):** Additional conditions appended by the rights holder to their own grant, with the explanation of each.

---

## Layer 1 — MIT-Licensed Parts (They Keep Their Own License)

The following parts are MIT-licensed (or follow the license decided in their official repositories) and keep it, unchanged, by this file:

* The `ALEAPP/` folder: copies of ALEAPP by Alexis Brignoni and contributors (<https://github.com/abrignoni/ALEAPP>), MIT;
* The `ILEAPP/` folder: copies of iLEAPP by Alexis Brignoni and contributors (<https://github.com/abrignoni/iLEAPP>), MIT;
* The `base/` subfolders of the ALEAPP and ILEAPP script trees: unchanged copies of ALEAPP or iLEAPP modules;
* The parts of ALEAPP/iLEAPP code that a LEXIS module reproduces: MIT, per upstream;
* Code proposed to the ALEAPP or iLEAPP projects: follows the license of those projects;
* Every other third-party component, with its own license as listed in the `NOTICE` file (for example: Tesseract and `tessdata_fast`, Apache-2.0; Leptonica, BSD-2; the Python runtime, PSF license; PyInstaller, GPL-2.0 with bootloader exception).

This license does not relicense, and cannot relicense, any part governed by another license.

---

## Layer 2 — GPL-3.0-Licensed Parts (Standard GPL)

The following parts are LEXIS and are licensed under the standard GNU GPL-3.0, subject to the custom clauses of Layer 3:

* The LEXIS program: the executable, `src/`, `installer/`, `tools/`, the test projects, and the build scripts;
* The LEXIS modules: `ALEAPP/scripts/lexis_artifacts/` and `ILEAPP/scripts/lexis_artifacts/` (modules, shared functions, extensions in the `patches/` subfolder);
* Every file carrying the notice `# LEXIS module (c) gk-forensics`;
* The analysis views, the reader, and the documentation;
* The reserved (LE) modules (see custom clause **C2**): they are LEXIS too, and Layer 3 governs their distribution.

A file that is a LEXIS module in a version published by the rights holder remains LEXIS even if moved or if notices are removed in an unauthorized copy. *"Protected parts of LEXIS"* means the copyrightable elements of LEXIS: source code, object code, modules, functions, analysis views, and documentation.

Under the GPL-3.0 base, and subject to Layer 3, any person may:

* **a)** Use LEXIS, unmodified or modified, for any purpose or activity, including commercial, institutional, law enforcement, judicial, consulting, expert (perito), and fee-based forensic analysis work;
* **b)** Run LEXIS internally, also modified, without any obligation to share, so long as it is not conveyed or made available to third parties;
* **c)** Convey LEXIS or a LEXIS-based work, provided the whole work is licensed under GPL-3.0, in source form (Corresponding Source), with all notices intact and no additional restrictions: copyleft propagates, so whatever is built on LEXIS and conveyed stays open, forever;
* **d)** Redistribute identical copies published by the rights holder, free of charge or for the mere cost of physical media, with this license and all notices.

Charging clients or organizations for analysis, consulting, or expert services performed using LEXIS is always permitted: **what is charged for is the work, never LEXIS.**

---

## Layer 3 — Custom Clauses (Appended by the Rights Holder)

Without prior written permission from the rights holder, nobody may:

### C1. Sell or Charge for LEXIS Itself
No selling, renting, leasing, standalone fee, or per-seat/per-copy license fee for LEXIS or any protected part of it — including bundling LEXIS as a paid commercial product or paid software component, or offering LEXIS as a paid service (hosted, SaaS, per-seat/per-use access) where the fee is charged for the use of LEXIS itself rather than for professional analysis work.

> **Why:** The project must not be commercially exploited without authorization; paid professional work done with LEXIS remains free (see Layer 2a), because what is charged for is the work, not the tool.

### C2. Reserved (LE) Modules: LEXIS Attribution, Controlled Delivery, Conditional Republishing
The reserved modules (`WAdec_LE`, `WCdec_LE`, `LVdec_LE`, `PVdec_LE`, `VUdec_LE`, `KSdec_LE`, `ABdec_LE`, and successors) are LEXIS code and must remain attributed to **LEXIS / gk-forensics** for copyright purposes: the copyright attribution is permanent and may not be removed, obscured, or altered.

They are not published in the repository: they are given only on request, after a check, and only to:

1. Law enforcement and judicial police, for their work;
2. The judiciary and its experts (court-appointed consultants and experts);
3. Party-appointed experts and other forensic analyses meant for proceedings or otherwise with legal standing, on devices or extractions the recipient is entitled to analyse;
4. Forensic research by academic or public institutions, without commercial purpose.

Each distribution is a personal `.lexislicense` file carrying the modules encrypted with a key of its own and marked with the holder's name; activation must be done before processing extractions.

A recipient may republish or redistribute the reserved modules, provided that they:

* **(a)** Keep the `LEXIS / gk-forensics` copyright attribution intact;
* **(b)** Indicate the license under which the modules were released (this license: GPL-3.0 base + Layer 3); and
* **(c)** Assume all responsibility for their own redistribution and use.

The rights holder does not publish these modules itself and assumes no responsibility for a third party's republishing.

> **Why:** Decrypting protected application stores can fall under anti-circumvention rules (e.g., 17 U.S.C. § 1201) and under the laws of the user's jurisdiction. The rights holder keeps copyright attribution and traceability (a leaked key or module names the license it came from); whoever republishes the modules assumes the legal responsibility for that redistribution.

### C3. Remove or Alter Notices
No removing, obscuring, or altering copyright notices, license notices, or rights-management information in LEXIS.

> **Why:** Attribution and traceability; the notices are part of the grant.

### C4. Imply Permission
Permission is valid only if granted explicitly in writing by the rights holder (including via an official `@gk-forensics.com` email), stating the beneficiary, the exact permitted acts, and the duration. Silence, inaction, or tolerance never implies permission.  
**Requests:** [info@gk-forensics.com](mailto:info@gk-forensics.com)

> **Why:** Legal certainty — no accidental or by-conduct licenses.

### C5. Terminate with Cure
A breach of this license infringes the rights holder's copyright; the rights holder reserves all legal remedies. Following the GPL-3.0 § 8 model: if a user breaches and ceases all violations promptly, rights may be reinstated — except for deliberate, repeated, or bad-faith violations (selling LEXIS, conveying a closed LEXIS-based work, republishing reserved modules in breach of C2), which terminate the license permanently; upon permanent termination the party must stop using and conveying LEXIS and remove/destroy copies to the extent required by applicable law.

> **Why:** Enforcement with a fair cure path, and permanent loss only for deliberate abuse.

---

## General Provisions

* **Proof of origin.** LEXIS may include technical markers or identifiers indicating its origin, also in modified copies; the rights holder may use them to demonstrate the provenance of files or code portions, in compliance with applicable law.
* **Prior releases.** This license governs versions published on or after the effective date; earlier releases remain governed by the license terms under which they were published. This license does not restrict the use of code taken from those versions.
* **No warranty.** LEXIS IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING ANY IMPLIED WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE, ACCURACY, OR NON-INFRINGEMENT. TO THE MAXIMUM EXTENT PERMITTED BY APPLICABLE LAW, THE RIGHTS HOLDER SHALL NOT BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, OR CONSEQUENTIAL DAMAGES (INCLUDING LOSS OF DATA, PROFITS, OR BUSINESS INTERRUPTION) ARISING OUT OF THE USE OR INABILITY TO USE LEXIS. In forensic and investigative workflows, the examiner must always independently verify analysis results against original sources.
