# LEXIS License

Version 2.1 — 10 December 2026. Rights holder: gk-forensics (author G33KF), "the rights holder".

LEXIS presents the raw data of extractions in readable analysis views, and with its modules reads what ALEAPP
and iLEAPP do not cover.

In short: LEXIS may be used free of charge, as provided, for any analysis, professional work included. Without the
rights holder's written permission it is forbidden to use its code to build other software, or to take its functions,
analysis views and code into other products or resell them. ALEAPP and iLEAPP stay under the license decided in their
official repositories (today MIT); the LEXIS code and modules, also where they extend their modules, are under this
license.

## 1. Subject

"LEXIS" is everything distributed in this repository and in the LEXIS packages: the executable program, the source code,
the analysis views (the way LEXIS orders, links and presents the raw data: by application, conversation, person, time
and place, with their texts, their rules and their look), the LEXIS modules, the modules LEXIS writes, the
documentation, the translations and the images. "LEXIS modules" are all the files in the ALEAPP/scripts/lexis_artifacts/
and ILEAPP/scripts/lexis_artifacts/ folders (modules, shared functions, extensions in the patches/ subfolder), except
the unchanged copies of ALEAPP or iLEAPP modules in the base/ subfolder; so are, wherever they are, the files whose
first line, or second after a "#!" line, carries the notice "# LEXIS module (c) gk-forensics". A file that is a LEXIS
module in the version published by the rights holder stays one even if it is moved or the notice is removed from a copy.
Every copy, translation or adaptation of LEXIS, and every portion that reproduces copyright-protected parts of it, in
any language or form, is LEXIS too. The only exceptions are those in point 3.

## 2. Permitted, free of charge

- **a)** Using LEXIS as provided, without modifying it, for any analysis and any purpose, including the professional
  work of examiners and experts, that of companies and public bodies, and that of law enforcement and the
  judiciary. "As provided" also covers the LEXIS modules used inside LEXIS, ALEAPP or iLEAPP, and the modules
  LEXIS writes from the recipes the examiner validated, used the same way.
- **b)** Reading and studying the source code and the documentation, and downloading or cloning a copy to do so.
- **c)** Redistributing, free of charge, identical copies of the repository or of a LEXIS package published by the
  rights holder, with this license and the copyright notices.
- **d)** Forking the repository on GitHub through GitHub's features, as provided by section D.5 of GitHub's Terms of
  Service. A fork stays under this license.
- **e)** Modifying LEXIS and the modules LEXIS writes for one's own use, for example to correct an error or adapt a
  module to a case, without distributing the modified version; and handing the modules used in an analysis,
  modified or not, to the parties, experts and authorities of the proceedings so they can verify it.

Whoever uses LEXIS must keep this license, the copyright notices and the rights-management information in the
files.

## 3. Not covered by this license

- **a)** The ALEAPP/ and ILEAPP/ folders contain copies of ALEAPP and iLEAPP by Alexis Brignoni and contributors. The
  files of those projects, their artifact modules (scripts/artifacts/ folders) included, stay under the license
  decided in their official repositories (today the MIT license, whose notice must be kept), or under the license
  stated for each in the LICENSES/ folders inside them. The LEXIS code and the LEXIS modules defined in point 1
  stay under this license instead, also where they extend an ALEAPP or iLEAPP module, load it as their base,
  reproduce parts of it or change a file of those projects (the changes in the lexis_patches/ folders): only the
  parts reproduced from those projects' files stay under those projects' license, whose notice must be kept,
  while what LEXIS adds or changes is under this license.
- **b)** The code proposed to the ALEAPP and iLEAPP projects (ALEAPP_Proposals/ and ILEAPP_Proposals/) is offered to
  those projects under their MIT license, even where it matches a LEXIS module in whole or in part.
- **c)** Third-party components, whether listed in the `NOTICE` file or carrying their own license notice, stay under
  their own licenses. So do the portions of code other authors contributed to LEXIS under the MIT license, listed
  in the `NOTICE` file, as far as they hold the rights to them.
- **d)** The reserved (LE) modules. They are not published with LEXIS and are licensed only under the LEXIS LE License
  (`LICENSE-LE.md`).

## 4. Forbidden without the rights holder's written permission

- **a)** Using the code of LEXIS, or parts of it, to build other software: modifying it and distributing the modified
  version, or taking its code or modules, or its functions reproducing protected parts, as the basis of new
  software.
- **b)** Taking the functions, the analysis views or the code of LEXIS to incorporate, integrate, link, translate or rewrite
  them, reproducing protected parts, into another product or service, free or paid. For example:
  - software that is sold, licensed for a fee or by subscription;
  - a paid service, cloud or SaaS included;
  - software distributed free of charge but used to sell other products or services;
  - another forensic tool distributed to others, including copies or versions of ALEAPP or iLEAPP published or
    distributed with LEXIS modules inside, except the code in point 3 b). Copying a LEXIS module, unmodified, into
    one's own ALEAPP or iLEAPP installation to run it stays permitted (point 2 a).
- **c)** Selling LEXIS or parts of it, or charging for them in any form, also as part of another product. Charging for
  one's own analysis work done with LEXIS stays permitted (point 2 a).

Permission is requested from the rights holder at info@gk-forensics.com. The rights holder decides whether to
grant it, on what terms and for how long. Permission is valid only if given in writing by the rights holder,
including by email from an @gk-forensics.com address, and states the beneficiary, the authorised uses and the
duration. No permission is implied by tolerance, silence or conduct.

## 5. Notices and rights-management information

Removing or altering the copyright notices or the electronic rights-management information in LEXIS is forbidden.

## 6. Proof of origin

LEXIS carries information that identifies it, also in modified copies. The rights holder may use it to show where
a file, or a portion of it, comes from.

## 7. Infringement

Any use of the parts of LEXIS subject to this license forbidden by point 4 and not authorised in writing by the
rights holder, except as allowed by the applicable law,
infringes the rights holder's copyright. The rights holder reserves every civil and criminal remedy. Whoever
breaches this license also loses the uses permitted by point 2.

## 8. Earlier versions

This license applies to the versions of LEXIS published on or after 5 December 2026. Versions published before
that date stay, for anyone who obtains a copy, under the license they were published with: the MIT license for the
LEXIS program, the LEXIS Modules License 1.0 of 28 November 2026 for the LEXIS modules. Versions published from 5
to 9 December 2026 stay under version 2.0 of this license. This license does not restrict the use of code taken from
those versions.

## 9. Warranty and liability

LEXIS is provided "as is", without warranty of any kind. The rights holder is not liable for damages arising from
its use, to the extent the law allows. Analysis results must always be checked by the examiner against the source.
