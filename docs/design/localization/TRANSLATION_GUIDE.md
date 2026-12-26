# FileCat localization: translation guide

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. It is for the people and the drafting
workflow that write and review FileCat's translations, and for maintainers who add a language. Sections 1 to 6 and
8 are the text of the future `docs/TRANSLATING.md` (§9.2 has its outline); section 9 holds the drafts of the contribution documents.

## 1. What is translated and what is not

Translated: everything FileCat itself shows or speaks in the desktop application and in filecat-tui, the installers,
and the texts FileCat gives to the operating system (the desktop entry, the bundle's strings, the permission
prompt's sentence).

Not translated, and never to be translated inside a message:

- file names, paths, anything a placeholder brings in;
- the terms of the do-not-translate list (`GLOSSARY.md` §2): product names, format and protocol names, technical
  identifiers;
- key names (FileCat writes them from a table: `FORMATTING.md` §11);
- command IDs, option names (`--ui-language`), environment variables, settings tokens.

Logs, exported data and the diagnostics archive stay English and have no entries in the translation files.

## 2. How the files work

- One language has one folder, `lang/<language>/`, with one PO file per component and area
  (`lang/de/FileCat.Core/Jobs.po`). Any PO editor opens them (Poedit, for example), and so do translation servers that
  read PO files (Weblate, Crowdin).
- An entry's context (`msgctxt`) is the message's ID. Never change it. The English text (`msgid`) is written by the
  tool; a change to it has no effect.
- The comments that start with `#.` come from FileCat: the note, what each placeholder holds with an example, the
  role, a length limit, and "Safety-critical: review first" where it applies. Read them before translating.
- **Placeholders** look like `{name}`. Keep every placeholder of the English text, spelled exactly. You may move
  them and repeat them. You cannot format them: the number, the size with its unit, the date, the key name and the
  quotation of a path are written by FileCat in the right form for your language.
- **Plural entries** have one form per plural category of your language. Each form is a whole sentence. The number
  is the placeholder named in the comment; write it in every form, unless the form is used for exactly one number
  in your language (German "one" is only ever 1, so "Eine Datei" is allowed; French "one" is 0 and 1, and Russian
  "one" is 1, 21, 31, …, so the number must be there).
  Where FileCat never shows the text for the number 1, the English singular form is the same sentence as the
  plural one and may hold plural words ("items", "them"): write the correct form for each category of your
  language all the same. A second number in the sentence does not choose the form: the comment names the one
  that does, so word the rest so that it is right for any value of the other (a label with the number after a
  colon is always safe).
- **Selector entries** are several entries with the same ID and a key in square brackets (`[trash]`,
  `[recycleBin]`). Translate each as its own complete sentence; do not try to make them share words.
- **Terminal hint rows** (role `hint`) list keys and their actions. Keep the items in the same order and separated
  by two spaces; translate only the words: the signs between keys and the keys written as text stay as they are. Several rows with `@1`, `@2`, … are the same row in decreasing widths:
  each must be no wider than the one before, and the last one must fit the stated number of cells. Shorten the
  words, never the keys.
- **Access keys**: an underscore before a character marks the access key (`_File`). Keep exactly one. The comment
  names the group in which access keys must differ. Section 5 gives your language's convention.
- A literal brace is written `{{` or `}}`. A line break in the English text must stay a line break.
- Never type a direction mark, an isolate or any invisible character. If literal Latin text inside a Hebrew
  sentence needs to keep its direction, write `{ltr:C++}`.
- **States.** A draft is marked fuzzy ("needs work" in most editors). When you have checked an entry, clear the
  mark: that is your approval. If the English text changes later, the entry becomes fuzzy again and shows the old
  English text for comparison.

## 3. Notes: what a translator can expect, and what a developer must write

A note says what the English text alone does not: where the text appears, what a short word refers to, what a
placeholder holds, whether a word is a verb or a noun.

Rules for whoever writes or corrects a note (the converter of a surface, later any developer):

1. Say where the text shows and what triggers it: "Status line after a copy job ended with skipped items."
2. For a word or a short phrase, say its part of speech and what it acts on: "Button. Verb: starts the copy."
   "Column header. Noun: the file's size."
3. For every `text`, `msg` and `code` placeholder, say what it holds: "{detail}: the operating system's own
   message, in the system's language." "{reason}: a complete sentence from FileCat, already translated."
4. Say what must stay short and why: "Shown in a 14-cell column."
5. Do not explain grammar of a particular language, and do not write the note in another language than English.
6. A note is at most 400 characters.
7. A note never prescribes the form of a translation ("verb in the command form", "use the infinitive"). The
   role and the language's style guide decide the form: the title of an operation is an imperative-like phrase
   in English ("Copy “a.txt” to D:\Backup") and a verbal noun in Slovak or Hebrew. Name the English part of
   speech only where it tells two meanings apart (rule 2).

## 4. Roles and their conventions

The role is in every entry's comments. It decides capitalization, final punctuation and tone; section 5 gives the
form for each language.

| Role | What it is | English convention |
|---|---|---|
| `button`, `choice` | A button, a check box, a radio button, a list choice | Sentence case; no final period; a verb for an action |
| `menuHeader`, `menuItem`, `commandTitle`, `keyBar` | Menu texts, command names, function-key labels | Sentence case; "…" at the end when the command asks for more before it acts; `keyBar` labels are one short word |
| `commandDescription`, `tooltip`, `accessibleHelp`, `help` | Explains what something does | Full sentences with final period; a tooltip takes the final punctuation of its English text, which often has none |
| `title`, `label`, `column`, `inspectorLabel`, `placeholderText` | Names of things on screen. The title of an operation ("Copy 5 items to D:\Backup") names what the operation does and takes the form a language gives the title of an action (§5) | Sentence case; no final period. A label keeps a colon where the English text has one, in the language's own spacing; where FileCat joins a label and a value itself, the label has none |
| `inspectorValue` | A value in an inspector row | As short as the fact allows; no final period |
| `status`, `notification`, `announcement` | What happened or is happening | Full sentences with final period; a progress text may end with "…" |
| `dialogBody`, `question` | The text of a dialog | Full sentences; a question ends with a question mark and can be answered by the buttons |
| `error` | What went wrong | A full sentence that names what FileCat could not do and, where known, why; no blame, no "please" |
| `report` | A line of a report | Label-like or a full sentence, as the English is |
| `accessibleName` | What a screen reader says for a control | A noun phrase; no final period; no "button" or "list" (the screen reader adds the control type) |
| `hint` | A terminal row of keys and actions | Key first, then one or two words; no period |
| `typedWord` | A word the user must type to confirm | Lower case; typeable without an input method (section 5 gives each language's word) |
| `proposedName` | A name FileCat proposes for a file or an item | A valid file name: no `\ / : * ? " < > \|`, no final period or space |
| `keywords` | Search words for a command, separated by `;` | Lower case; add the words a user of your language would type, including common English ones |
| `consoleHelp` | Text printed in a terminal before the screen starts | Plain sentences; option names stay as they are |
| `installer`, `native`, `system` | Setup pages, start-up refusals, texts in system files | Full sentences. Installer and system texts appear before a user can choose a language, so a language's are shipped only once they are reviewed. A native program shows its texts only in the language that the user chose, so those ship with the language like its other drafts |

## 5. Style guides by language

Each language has one style guide, `lang/<id>/STYLE.md`, and the rules for every language are in `lang/STYLE.md`.
The sections below are the first versions; package L-D1 copies them into those files, and from then on the
files are the source. A drafting batch carries both (§7.2), the validator checks what a machine can check of
them (V-10, V-11, V-12), and the reviewer's checklist (§8.3) asks for the rest.

What package L-D1 writes: `lang/STYLE.md` holds the heading "# FileCat style guide: rules for every language"
and the text of §5.0 below without its template. `lang/<id>/STYLE.md` holds the heading "# FileCat style
guide: <the language's English name> (<id>)", the sentence "The rules for every language are in
[../STYLE.md](../STYLE.md); this file adds what is particular to <name>.", the language's table as it stands
in its section, and the further tables that follow that section here (the Czech and Slovak false friends in
the Slovak file, the Russian calques in the Ukrainian file). A reference to another section of this appendix
becomes a link to `docs/design/localization/TRANSLATION_GUIDE.md`. `StyleGuideTests` (`TESTS.md` §7) holds
that every registered language that is neither English nor a test language has its file with every row of the template.

Who wins: the language's reviewer of record. A reviewer who disagrees with a rule changes `STYLE.md` first (one
commit, with the reason), then the translations; until then the rule holds. The row "For the reviewer to confirm"
names the points this plan could not settle from the vendors' guides alone.

Where the rules come from: the operating-system vendors' published style guides and terminology for each language
(`SOURCES.md` §3) and Unicode CLDR 49. They were read for rules and for the established word for a system concept;
no sentence of theirs is in FileCat's catalogs. Where the vendors differ (Microsoft and Apple address the German
reader differently, for example), the guide takes the form that fits all three systems and avoids the difference
where the language allows it.

### 5.0 Rules for every language, and the template

These rules hold in every language and are not repeated below:

1. **One catalog per language** serves the desktop app, the terminal app and all three systems. A text that names
   a system's own thing (the Recycle Bin, Finder) is a message with one variant per system; the glossary gives the
   term for each (`GLOSSARY.md` §4).
2. **Translate the meaning, not the words.** Keep what the message commits to (what will be deleted, what cannot be
   undone, what stays); never add a promise, a warning or a politeness the English text does not make (the form a language's own guide gives to an instruction, such as the Chinese 请, is not an added politeness).
3. **Never address the user where a neutral form exists.** Commands, buttons, menu items and titles use the
   language's command form (row "Commands"). Sentences avoid forms that depend on the user's gender.
4. **Sentence case** for everything the language capitalizes at all; no final period on titles, labels, buttons,
   menu items and column headers; full sentences end with the language's period.
5. **The ellipsis** is the character U+2026, directly after the word, in commands that ask for more before they
   act and in progress texts.
6. **Placeholders** stay exactly as they are (`{name}`, `{count}`). The program writes numbers, dates, sizes,
   percentages and key names; a translation never writes a digit group, a unit or a key name by hand. A translation
   may move a placeholder and must keep every one of them.
7. **Plural messages** have one text for each category of the language; each is a whole sentence. A form may
   leave the number out only where it covers exactly one number in the language (German "one" covers only 1;
   French "one" also covers 0 and Russian "one" also covers 21, so they keep the number): rule V-04.
8. **Quotation marks around a name** are the language's (`FORMATTING.md` §8.1); no text starts with a name where
   the sentence can be turned.
9. **Terms** come from the glossary; a do-not-translate term stays unchanged and takes no inflection.
10. **Length**: the entry's limit, if it has one, is binding; a terminal hint is as short as the language allows.
    A label of the function-key bar has nine cells, as the longest English label has: use the language's short word for
    the action, and abbreviate with a period where no short word exists (the label's tooltip and its accessible
    name carry the command's full title).
11. **Marks that are not sentence punctuation stay.** The "!" of the key-bar label "Delete!" (it marks the
    permanent form of the command), the ";" between keywords and between file masks, and the signs inside a hint row are part of the text's syntax. A style guide's rule against exclamation marks or semicolons concerns sentences. Where the whole phrase for the permanent form fits the label's cells, it replaces the mark (Chinese "永久删除"); otherwise the verb is abbreviated and the mark stays ("Suppr.!"), without the opening mark of Spanish and without the space that French writes before "!".

A style guide is a table with exactly these rows (a further language starts from this list, §10.1):

| Topic | Holds |
|---|---|
| Sources | The vendor guides the rules were taken from |
| Address | The pronoun and verb form where the user must be addressed |
| Commands, buttons, menu items | The grammatical form of an action's name |
| Messages and questions | How status, error and question sentences are built |
| Gender-neutral wording | Two or three patterns with an example each |
| Capitalization and final punctuation | What differs from rule 4, if anything |
| Ellipsis | What differs from rule 5, if anything |
| Quotation marks | The marks and their spacing |
| Spacing and punctuation | No-break spaces, punctuation width, dashes, apostrophes |
| Numbers with words | How a counted noun agrees; an example for each plural category |
| Units | The word for byte and the unit abbreviations |
| Key names | Which key names are translated |
| Access keys | The convention of `UI_AND_PLATFORMS.md` §3.1 for this language |
| Platform terms that differ between Windows, macOS and Linux | The system concepts whose names differ, with the term for each system |
| Typed confirmation words | The words a user types to confirm (`UI_AND_PLATFORMS.md` §5.6) |
| Pitfalls | What goes wrong most often in this language |
| For the reviewer to confirm | Open points |

### 5.1 Spanish (es)

| Topic | Rule |
|---|---|
| Sources | Microsoft Spanish (Neutral) Style Guide, with the Spain and Mexico localization style guides; Microsoft Terminology Collection (Spanish); Microsoft Support and Apple Support pages for Spain and Mexico; GNOME Help and the KDE Dolphin handbook in Spanish (names of system things only); Unicode CLDR 49, locales es and es-419 |
| Address | One neutral Spanish for Spain and Latin America. Write so that no form of address shows: infinitive, impersonal "se", noun phrase. Where the user must be addressed: tú ("Elige una carpeta."); plural "ustedes", never "vosotros"; object pronoun "lo", not "le"; simple past, not present perfect ("Se eliminó", not "Se ha eliminado") |
| Commands, buttons, menu items | Infinitive: "Abrir", "Guardar como…", "Seleccionar todo", "Cambiar nombre". A noun for the name of a thing: "Propiedades", "Configuración". OK is "Aceptar". Never an imperative on a control |
| Messages and questions | Error: "No se puede" + infinitive ("No se puede abrir el archivo."); "No se pudo" only when the past matters; "Error al" + infinitive for "failed to"; "No se encuentra …" for "not found"; never "ha ocurrido", never "fallo", no exclamation mark. Progress: gerund ("Copiando archivos…"). Result: impersonal ("Se copiaron 3 archivos."). Question: the infinitive question ("¿Eliminar 3 elementos?"); "¿Seguro que quieres …?" only where the English text asks "Are you sure" |
| Gender-neutral wording | 1. Ask about the action, not about the person: "¿Eliminar 3 elementos permanentemente?" (not "¿Estás seguro/segura …?").<br>2. Name the thing or the state: "Permiso denegado.", "Sesión iniciada: {name}" (not "No estás autorizado").<br>3. A frame that needs no agreement with a placeholder: "Se eliminó {name}." (not "{name} eliminado") |
| Capitalization and final punctuation | Sentence case. Accented capitals are required ("Último acceso", "Árbol"). No final period on titles, labels, buttons, menu items, column headers; a full sentence ends with a period. Every question and exclamation opens with ¿ or ¡, also in a one-line dialog |
| Ellipsis | U+2026 directly after the word, no space: "Guardar como…" |
| Quotation marks | “{name}” (U+201C, U+201D) around a file name; ‘ ’ inside them. No quotation marks around text the user types |
| Spacing and punctuation | One space after a period; none inside parentheses; none before : ; ? !. The raya (—) only around an inserted element. A range of numbers: en dash without spaces ("204–206"). The program writes numbers, percent signs and unit spacing: Spain has 1.234,56 and "50 %", Latin America 1,234.56 and "50%" |
| Numbers with words | Two forms: singular for 1, plural for every other number, 0 included: "1 archivo", "2 archivos", "5 archivos", "21 archivos", "0 archivos". A participle agrees with the noun in number and gender: "1 archivo copiado", "2 carpetas copiadas". The form for whole millions (category `many`) takes "de": "{count} de archivos" ("1 000 000 de archivos") |
| Units | KB, MB, GB, TB, PB, EB (Microsoft Terminology; CLDR writes kB). "1 byte", "2 bytes". Rate "{size}/s". s, min, h, d without a period |
| Key names | Ctrl, Alt, Mayús; Entrar, Esc, Tab, Espacio, Retroceso, Supr, Ins, Inicio, Fin, Re Pág, Av Pág; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Mayús+N"). A key is pressed with "presionar", not "pulsar" |
| Access keys | A letter of the word: "_Archivo", "Guardar _como…". á é í ó ú ñ ü only when no other letter of the text is free; never an added letter in parentheses. The first letter for the main commands, then a letter near the start of the word; i, l, t, r, f and g, j, p, q, y last. Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Bin: W "Papelera de reciclaje"; M "Papelera" in Spain, "Basurero" in Latin America; L "Papelera". Settings: W "Configuración"; M "Ajustes del Sistema" in Spain, "Configuración del Sistema" in Latin America. File manager: W "Explorador de archivos"; M "Finder"; L "Archivos". Home folder: M "carpeta de inicio"; L "carpeta personal". Where no system is named FileCat says "papelera", "configuración", "carpeta personal" |
| Typed confirmation words | delete: "eliminar"; replace: "reemplazar"; discard: "descartar" |
| Pitfalls | 1. "archivo" is a file; an archive is "archivo comprimido", never bare "archivo" and never "fichero". Pack with its object is "Crear archivo comprimido…", never "comprimir en archivo comprimido".<br>2. Regional words: "equipo" or "PC" without article (not "ordenador", "computadora"), "predeterminado" (not "por defecto"), "informe" (not "reporte"), "error" (not "fallo"), "tomar" (not "coger").<br>3. "{name} eliminado" is wrong for a feminine noun: "Se eliminó {name}.".<br>4. "solo" without accent; "cifrado" (not "encriptación"); "origen" (not "fuente", which is a font).<br>5. "Asegúrate de que …" keeps "de"; "Es posible que …" takes none.<br>6. Acronyms have no plural s ("los PC", "los CD") |
| For the reviewer to confirm | 1. tú (Windows, macOS) or usted (Linux desktops, Microsoft's server products) where address cannot be avoided.<br>2. link: "vínculo", "vínculo simbólico", "vínculo físico" (Microsoft) or "enlace", "enlace simbólico", "enlace duro" (Linux desktops, Unix usage).<br>3. keyboard shortcut: "combinación de teclas" (Microsoft) or "atajo de teclado" (Apple, the Linux desktops; Microsoft's regional guides reject it).<br>4. rename: "Cambiar nombre" (Microsoft) or "Renombrar".<br>5. macOS names that differ between Spain and Latin America (Papelera and Basurero, Ajustes and Configuración del Sistema): one catalog cannot show both |

### 5.2 Brazilian Portuguese (pt-BR)

| Topic | Rule |
|---|---|
| Sources | Microsoft Portuguese (Brazil) Localization Style Guide, with the Portugal guide for the differences; Microsoft Terminology Collection (Portuguese, Brazil); Microsoft Support and Apple Support pages for Brazil; GNOME Help and the KDE Dolphin handbook in pt_BR (names of system things only); Unicode CLDR 49, locale pt |
| Address | você, mostly implicit: the verb in the third person without the pronoun ("Selecione uma pasta."). An explicit "você" only where the sentence needs it. Never tu, never "o usuário" for the reader |
| Commands, buttons, menu items | Infinitive: "Abrir", "Salvar como…", "Selecionar tudo", "Renomear". A noun for the name of a thing: "Propriedades", "Configurações". Never an imperative on a control |
| Messages and questions | Error: "Não é possível" + infinitive ("Não é possível abrir o arquivo."); "Não foi possível" only when the past matters; "Falha ao" + infinitive for "failed to"; short nominal forms ("Arquivo não encontrado."); never "ocorreu". Progress: gerund ("Copiando arquivos…"). Instruction: imperative of você ("Selecione …", "Verifique se …"). Question: the infinitive question ("Excluir 3 itens?"); "Tem certeza de que deseja …?" only where the English text asks "Are you sure" |
| Gender-neutral wording | 1. State the fact, not the user's state: "Conexão com o servidor estabelecida." (not "Você está conectado/conectada").<br>2. "ter" + noun: "Você não tem permissão para alterar esta pasta." (not "Você não está autorizado").<br>3. Infinitive question: "Excluir 3 itens permanentemente?" (it has no participle that agrees with the user) |
| Capitalization and final punctuation | Sentence case everywhere, also where Windows itself follows English title case; a system's own name keeps the system's capitals ("Lixeira", "Área de Trabalho"). Lower case after a colon. No final period on titles, labels, buttons, menu items, column headers; a full sentence ends with a period |
| Ellipsis | U+2026 directly after the word, no space: "Salvar como…" |
| Quotation marks | “{name}” (U+201C, U+201D) around a file name; ‘ ’ inside them |
| Spacing and punctuation | No comma before "e", "ou", "nem" in a series. A range of numbers: en dash without spaces. No placeholder of the types `name`, `path`, `text`, `msg`, `key` or `command` directly after a preposition that contracts with an article (de + o = do, em + a = na; a number or a duration may follow: "{done} de {total} itens"): write "Destino: {name}" or "da pasta {name}". The program writes numbers, the percent sign (no space before it) and unit spacing |
| Numbers with words | Two forms; the singular covers 0 and 1, so it always holds the number: "0 arquivo", "1 arquivo", "2 arquivos", "5 arquivos", "21 arquivos". A participle agrees with the noun: "1 arquivo copiado", "2 pastas copiadas". The form for whole millions (category `many`) takes "de": "{count} de arquivos" ("1.000.000 de arquivos") |
| Units | KB, MB, GB, TB, PB, EB (Microsoft Terminology; CLDR writes kB). "1 byte", "2 bytes". Rate "{size}/s". s, min, h, d without a period |
| Key names | English names: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn. Space bar "Espaço"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N"). A key is pressed with "pressionar" |
| Access keys | A letter of the word: "_Arquivo", "Salvar _como…". Order of choice: first letter of the first word, first letter of the second word, then second letters. á à â ã ç é ê í ó ô õ ú only when no other letter of the text is free; i, l, t, r, f and g, j, p, q, y last. Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Bin: W "Lixeira"; M "Lixo"; L "Lixeira". Desktop: W "Área de Trabalho"; M "Mesa". Downloads: W "Downloads"; M "Transferências". Settings: W "Configurações"; M "Ajustes do Sistema". File manager: W "Explorador de Arquivos"; M "Finder"; L "Arquivos". Home folder: M and L "pasta pessoal". Applications: M "Aplicativos". Delete: Microsoft and GNOME "excluir", Apple "apagar" (FileCat: "excluir") |
| Typed confirmation words | delete: "excluir"; replace: "substituir"; discard: "descartar" |
| Pitfalls | 1. "arquivo" is a file; an archive is "arquivo compactado", never bare "arquivo". Pack with its object is "Criar arquivo compactado…", never "compactar em arquivo compactado".<br>2. Microsoft says "substituir" for overwrite and for replace: overwrite is "sobrescrever".<br>3. Keep the English loans of Brazilian software: download, backup, link, log, site, and the key names.<br>4. The gerund is for progress only; no "gerundismo" for the future ("estaremos copiando").<br>5. "atalho" alone is the shortcut file; the keys are "atalho de teclado".<br>6. Portugal reads this catalog as foreign (arquivo and ficheiro, tela and ecrã, excluir and eliminar, salvar and guardar): a later pt-PT catalog starts from that list |
| For the reviewer to confirm | 1. tab: "guia" (Microsoft) or "aba" (KDE, everyday usage).<br>2. log: "log" (Microsoft, Brazilian usage) or "registro"; the journal stays "diário".<br>3. bookmark: "favorito" (Microsoft) or "marcador" (GNOME).<br>4. hard link: "link físico" (Microsoft); the machine-translated command pages say "link rígido".<br>5. The day abbreviation "d" (CLDR writes "dia", "dias") |

### 5.3 German (de)

| Topic | Rule |
|---|---|
| Sources | Microsoft German Localization Style Guide (2026 edition, with the 2024 spelling reform); Microsoft Terminology Collection (German); Microsoft Support and Apple Support pages; GNOME Help and the KDE Dolphin handbook in German (names of system things only); Unicode CLDR 49, locale de |
| Address | Avoid address: infinitive, noun phrase, passive. Where it cannot be avoided: Sie, capitalized, never du ("Wählen Sie einen Ordner aus."). The article replaces "Ihr" ("den Administrator", not "Ihren Administrator") |
| Commands, buttons, menu items | Infinitive with the object first and no pronoun: "Datei öffnen", "Speichern unter…", "Alles markieren", "Umbenennen". Undo is "Rückgängig", Cancel "Abbrechen". A noun for the name of a thing: "Eigenschaften", "Einstellungen" |
| Messages and questions | A full sentence with verb and article; passive where the agent does not matter ("Die Datei kann nicht geöffnet werden."); never a sentence that begins with "Kann … nicht" or "Konnte … nicht". "Fehler beim" + noun for "failed to" in a sentence ("Fehler beim Kopieren der Datei."), not "fehlgeschlagen"; a state or a result after a colon is the participle ("{title}: fehlgeschlagen"). Progress: passive ("Dateien werden kopiert…"). Question: the infinitive question ("3 Elemente löschen?"); "Möchten Sie …?" where the English text asks "Are you sure", without "wirklich" ("Möchten Sie 3 Elemente endgültig löschen?") |
| Gender-neutral wording | 1. The state of the thing, not a person: "Die Datei ist gesperrt.", "Gesperrt von: {name}".<br>2. The requirement as a noun: "Dafür sind Administratorrechte erforderlich." (not "Nur der Administrator darf …").<br>3. Plural or a neutral noun, never a gender star or colon; the role nouns Benutzer, Administrator, Besitzer stay as they are |
| Capitalization and final punctuation | German capitalization (nouns capitalized, the rest lower case); no title case. No final period on titles, labels, buttons, menu items, column headers. A full sentence, and every error message of more than one word, ends with a period; an English exclamation mark becomes a period |
| Ellipsis | U+2026 directly after the word, no space: "Speichern unter…" (as Windows writes it; not Duden's "Speichern …") |
| Quotation marks | „{name}“ (U+201E, U+201C) around a file name; ‚ ‘ inside them. Apostrophe U+2019 |
| Spacing and punctuation | The dash between clauses is the en dash with spaces; no em dash; a range of numbers has the en dash without spaces ("10–20"). "z. B.", "d. h." with a no-break space inside. A comma before an infinitive group with um, ohne, statt, anstatt, außer, als + zu. Compounds: up to three parts in one word, longer ones with one hyphen; a name or an English group is joined by hyphens ("ZIP-Archiv", "NTFS-Volume", "Drag-and-drop-Vorgang"). The program writes numbers and the percent sign |
| Numbers with words | Two forms: singular for 1, plural for every other number, 0 included: "1 Datei", "2 Dateien", "5 Dateien", "21 Dateien", "0 Dateien". The singular form may spell the number ("Eine Datei"), because it is only ever 1. The noun takes the case of the sentence: "in 2 Ordnern", "mit 5 Dateien" |
| Units | KB, MB, GB, TB, PB, EB (Microsoft style guide; CLDR writes kB). "1 Byte", "2 Bytes". Rate "{size}/s". s, min, h, T |
| Key names | Mixed case, never capitals: Strg, Alt, Umschalt; Eingabe, Esc, Tab, Leertaste, Rücktaste, Entf, Einfg, Pos1, Ende, Bild-auf, Bild-ab; arrows ↑ ↓ ← →; chords without spaces ("Strg+Umschalt+N"). On macOS "Ctrl", not "Strg" |
| Access keys | Any letter of the word: "_Datei", "Speichern _unter…". ä, ö, ü, ß only when every other letter is used. Never an added letter in parentheses; no item without an access key. Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Desktop: W "Desktop"; M and GNOME "Schreibtisch". File manager: W "Datei-Explorer" (also "Explorer"); M "Finder"; L "Dateien". Settings: W "Einstellungen"; M "Systemeinstellungen". Home folder: M "Benutzerordner"; L "Persönlicher Ordner". Applications: M "Programme". Hidden: W "versteckt" for the attribute and "ausgeblendet" for the view; GNOME "verborgen". Item: Microsoft "Element", Apple "Objekt". The bin is "Papierkorb" on all three |
| Typed confirmation words | delete: "löschen"; replace: "ersetzen"; discard: "verwerfen" |
| Pitfalls | 1. "Verknüpfung" is the Windows shortcut (.lnk); a link in the file system is "Link", "symbolischer Link", "Hardlink".<br>2. "markieren" is mark; "auswählen" is select for text and for a row of a list. The commands of the Mark menu say "select" in English and take "markieren" ("Alles markieren", "Markierung umkehren"): they act on the marked items.<br>3. A compound does not break at a line end: "Datenträgerabbild", "Speicherbelegung" need room.<br>4. "eventuell" is possibly, "aktuell" is current; "may" is "möglicherweise"; "invalid" is "ungültig"; "Billion" is not a billion.<br>5. A placeholder has no known gender or case: no article or adjective may depend on it („{name}“ ersetzen?).<br>6. One catalog with ß serves Switzerland too; its digit grouping comes from the program |
| For the reviewer to confirm | 1. The ellipsis without a space ("Öffnen…", Windows) against "Öffnen …" (Duden, GNOME, KDE, macOS).<br>2. link: "Link", "symbolischer Link", "Hardlink" against the vendors' "symbolische Verknüpfung" and "feste Verknüpfung".<br>3. panel: "Dateifenster", "Quellfenster", "Zielfenster" (this plan: the usual words of two-panel file managers) against Microsoft's "Bereich", which is also its word for scope and range.<br>4. working set: "Arbeitssatz" or "Sammlung"; disk image: "Datenträgerabbild" or "Image".<br>5. Page keys "Bild-auf", "Bild-ab" (Microsoft) or the keycap form "Bild↑", "Bild↓"; Retry as "Erneut versuchen" (Microsoft's "Wiederholen" is also Redo) |

### 5.4 French (fr)

| Topic | Rule |
|---|---|
| Sources | Microsoft French (France) Localization Style Guide (2025 edition); Microsoft Terminology Collection (French); Microsoft Support and Apple Support pages for France; GNOME Help in French and the KDE UserBase page on Dolphin (names of system things only); Unicode CLDR 49, locale fr |
| Address | vous, never tu, never "on" ("Sélectionnez un dossier."). No possessive: "Contactez l’administrateur.", not "votre administrateur" |
| Commands, buttons, menu items | Infinitive: "Ouvrir", "Enregistrer sous…", "Sélectionner tout", "Renommer". A noun for a menu, a title and the name of a thing: "Fichier", "Propriétés", "Suppression de fichiers". The choices of one list are all infinitives or all nouns. Cancel is "Annuler"; Undo always has its object: "Annuler l’action", "Annuler la copie" |
| Messages and questions | Error in nominal style: "Impossible de" + infinitive ("Impossible d’ouvrir le fichier."), "Échec de" + noun, "… introuvable", "… insuffisant", "n’est pas disponible". Progress: noun + "en cours" ("Copie en cours…"). No subjunctive and no semicolon: two short sentences. Question: the infinitive question ("Supprimer ce fichier ?"); "Voulez-vous vraiment … ?" only where the English text asks "Are you sure" |
| Gender-neutral wording | 1. A noun instead of a participle: "Connexion au serveur établie." (not "Vous êtes connecté").<br>2. "avoir" + noun: "Vous n’avez pas l’autorisation de modifier ce dossier." (not "Vous n’êtes pas autorisé").<br>3. Epicene and collective nouns ("propriétaire", "membre", "personne"); no middle dot |
| Capitalization and final punctuation | Sentence case: only the first word and proper nouns. Capitals keep their accents ("Édition", "À propos"). No capital after a colon. A text without a conjugated verb has no final period ("Suppression de fichiers"); a sentence with one, and every error message, ends with a period |
| Ellipsis | U+2026 directly after the word, no space: "Enregistrer sous…". Never after "etc." |
| Quotation marks | « {name} » with a no-break space (U+00A0) inside each mark; “ ” inside them. No quotation marks around the name of an interface element ("Cliquez sur Supprimer."). Apostrophe U+2019 |
| Spacing and punctuation | A no-break space (U+00A0) before : ; ! ? ("Nom :", "Continuer ?"); the colon of a label belongs to the translated text. No comma before et, ou, ni in a series. The en dash with spaces instead of an em dash. No "(s)" plural. "de", "le", "que" elide before a vowel, so no placeholder of the types `name`, `path`, `text`, `msg`, `key` or `command` follows them (a number may: "Vérification de {count} éléments"): "Propriétaire : {name}". The program writes numbers, the percent sign and unit spacing |
| Numbers with words | Two forms; the singular covers 0 and 1, so it always holds the number: "0 fichier", "1 fichier", "2 fichiers", "5 fichiers", "21 fichiers". In a noun + noun compound the second noun stays singular: "2 fichiers système", "3 raccourcis clavier". The form for whole millions (category `many`) takes "de": "{count} de fichiers" ("1 000 000 de fichiers") |
| Units | Ko, Mo, Go, To, Po, Eo (Microsoft; CLDR writes ko). "1 octet", "2 octets". Binary units Kio, Mio, Gio. Rate "{size}/s". s, min, h, j |
| Key names | Ctrl, Alt, Maj; Entrée, Échap, Tab, Espace, Retour arrière, Suppr, Inser, Origine, Fin, Pg préc, Pg suiv; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Maj+N") |
| Access keys | A letter of the word: "_Fichier", "Enregistrer _sous…". é è ê ë à â î and q, g, j, p, y only when no other letter is free. Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Settings: W "Paramètres"; M "Réglages Système". Home folder: M "dossier de départ"; L "dossier personnel". File manager: W "Explorateur de fichiers"; M "Finder"; L "Fichiers". Hidden: W "caché" for the attribute, "masqué" for the view. The bin is "Corbeille" on all three (Apple writes "corbeille") |
| Typed confirmation words | delete: "supprimer"; replace: "remplacer"; discard: "abandonner" |
| Pitfalls | 1. "Annuler" is Cancel and Undo: the Cancel button is the bare word, Undo names its object.<br>2. Microsoft says "remplacer" for overwrite and for replace: overwrite is "écraser".<br>3. "journal" is the log; the journal of an operation is "journal des opérations".<br>4. "chiffrement" (not "cryptage"), "prendre en charge" (not "supporter"), "non disponible" (not "indisponible"), "bibliothèque" (not "librairie").<br>5. A label built as "Nom" + ":" at run time loses the no-break space.<br>6. No English short forms: "application" (not "app"), "synchronisation" (not "synchro") |
| For the reviewer to confirm | 1. remove: "retirer" (Microsoft says "supprimer" for remove and for delete).<br>2. pause: "suspendre" (Microsoft) or "mettre en pause".<br>3. journal: "journal des opérations" or "journal de récupération".<br>4. unmark: "retirer la marque" or "démarquer".<br>5. KDE's name of the bin: "Corbeille" is assumed; the community page that was read says "Poubelle" |

### 5.5 Czech (cs)

| Topic | Rule |
|---|---|
| Sources | Microsoft Czech Localization Style Guide (2024); Internetová jazyková příručka of the Czech Language Institute, which the guide names as binding; Microsoft Terminology Collection (Czech); Microsoft Support and Apple Support pages; GNOME Help in Czech (names of system things only); Unicode CLDR 49, locale cs |
| Address | vy in lower case, second person plural ("Vyberte složku."), and only where address cannot be avoided. Never ty, never a capitalized Vy |
| Commands, buttons, menu items | Infinitive: "Otevřít", "Uložit jako…", "Vybrat vše", "Zrušit" (never "Storno"). The perfective verb for a single act ("Přesunout", "Smazat"); "Kopírovat" is the established exception. A noun for the name of a thing: "Vlastnosti", "Nastavení". Cancel is "Zrušit"; Undo is "Vrátit zpět"; "Zpět" alone is only the Back command of navigation |
| Messages and questions | Standard written Czech: "nelze" + infinitive for what cannot be done ("Soubor nelze otevřít."), not "nejde"; "Nepodařilo se" + infinitive for a failed attempt; "už" and "teď", not "již" and "nyní". Progress: reflexive verb with its subject ("Kopírují se soubory…"), a verbal noun only without a subject ("Ukládání…"), and for every value of one list of states; never the first person ("Ukládám…"). Result: reflexive or the long adjective ("Změny se neuložily.", "Soubor je uložený."). Question: the infinitive question ("Smazat 3 položky?"); "Opravdu chcete …?" only where the English text asks "Are you sure" |
| Gender-neutral wording | 1. Plural participle with vy: "Zadali jste nesprávné heslo." (not "zadal/zadala jste").<br>2. Describe the thing: "Zadané heslo není správné.".<br>3. A label and a colon for a person: "Vlastník: {name}", "Poslední změna: {name}" (not "{name} změnil(a) soubor") |
| Capitalization and final punctuation | Sentence case; only the first word of a name of several words has a capital ("Tento počítač"). The bin is "koš" with a small letter inside a sentence on every system ("přesunout do koše") and has a capital only where the name stands alone. No final period on titles (also when they are sentences), labels, buttons, menu items, column headers; a full sentence ends with a period. No exclamation mark, no semicolon |
| Ellipsis | U+2026 directly after the word, no space: "Otevřít…" |
| Quotation marks | „{name}“ (U+201E, U+201C) around a file name; ‚ ‘ inside them. No quotation marks around the name of an interface element ("Klikněte na Uložit.") |
| Spacing and punctuation | A no-break space after k, s, v, z, o, u, a, i ("v koši", "soubory a složky") and between a number and its noun ("5 souborů"); the import writes both. A one-letter preposition never stands directly before a number placeholder, because it changes with the number as it is spoken ("z 5", but "ze 7", "ze 12", "ze 100"): write "z celkem {total}" or a label ("Hotovo: {done}, celkem: {total}"). Time left is a label too ("zbývající čas: {left}"): the verb would have to agree with the number. The dash between clauses is the en dash with spaces; no em dash; a range of numbers has no spaces ("3–7"). A number + unit used as an adjective has no space ("12minutový"). An extension in lower case with its period ("soubor .docx"), a format name in capitals ("ve formátu PNG"). A placeholder is never declined: "do složky {name}", "Cíl: {name}" |
| Numbers with words | Three forms (one, few, other; 21 follows other): "1 soubor", "2 soubory", "5 souborů", "21 souborů". The verb agrees too: "Zkopíroval se 1 soubor.", "Zkopírovaly se 2 soubory.", "Zkopírovalo se 5 souborů."; a feminine noun changes it again ("Zkopírovala se 1 složka."). The way out is the label: "Zkopírované soubory: 5" |
| Units | kB, MB, GB, TB, PB, EB (Microsoft Terminology and CLDR agree on kB). "1 bajt", "2 bajty", "5 bajtů". Rate "{size}/s". s, min, h, d |
| Key names | English names: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn. Space bar "Mezerník"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N") |
| Access keys | A letter of the word: "_Soubor", "Uložit _jako…". A letter with a diacritic only when every other letter is taken. Never an added letter in parentheses; no item without an access key. Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Downloads: W "Stažené soubory"; M "Stahování". Settings: W "Nastavení"; M "Nastavení systému". File manager: W "Průzkumník souborů"; M "Finder" (declined: "ve Finderu"); L "Soubory". Delete: Windows "odstranit", macOS and GNOME "smazat" (FileCat: "smazat"). Tab: Microsoft "karta", Apple "panel". The bin is "koš" and the home folder "domovská složka" on all three; the Windows shortcut and the macOS alias are both "zástupce" |
| Typed confirmation words | delete: "smazat"; replace: "nahradit"; discard: "zahodit" |
| Pitfalls | 1. delete is "smazat", remove from a list is "odebrat"; never "odstranit" (Windows uses it for both); "vymazat" is wipe.<br>2. "obnovit" is restore and recover; refresh is "aktualizovat". Never one word for both on one screen.<br>3. An archive is packed with "zabalit" and unpacked with "rozbalit"; a tree node is collapsed with "sbalit" and expanded with "rozbalit": the object must make "rozbalit" clear.<br>4. The gender of the noun drives the predicate ("Soubor nebyl nalezen.", "Složka nebyla nalezena."): no shared text with a placeholder for the kind of item.<br>5. "vybrat" is select, "označit" is mark, "zaškrtnout" is tick a box: never swapped.<br>6. Czech and Slovak are separate catalogs; neither is derived from the other (the false friends are listed in the Slovak style guide, `lang/sk/STYLE.md`) |
| For the reviewer to confirm | 1. "Nepodařilo se …" for a failed attempt (Microsoft's own voice says "Nepovedlo se …").<br>2. report: "sestava" (Microsoft) or "zpráva".<br>3. warning: "upozornění" (Microsoft) or "varování" (Apple, GNOME).<br>4. reset: "resetovat" (Microsoft) or "obnovit výchozí".<br>5. journal "žurnál" against Microsoft's "deník"; disk image "obraz disku" against Microsoft's "bitová kopie" |

### 5.6 Polish (pl)

| Topic | Rule |
|---|---|
| Sources | Microsoft Polish Localization Style Guide (December 2026, with the spelling reform of 1 January 2026); Microsoft Terminology Collection (Polish); Microsoft Support and Apple Support pages; GNOME Help in Polish (names of system things only); Unicode CLDR 49, locale pl |
| Address | Second person singular with the pronoun omitted ("Wybierz folder."). If a pronoun must be written it is capitalized: Ty, Twój. Never Pan or Pani. What the user tells the program is first person ("Zapamiętaj moje hasło") |
| Commands, buttons, menu items | Imperative, second person singular: "Zapisz", "Zapisz jako…", "Anuluj", "Usuń", "Zmień nazwę", "Zaznacz wszystko". A noun for a menu and the name of a thing: "Plik", "Widok", "Właściwości". The description of what a command does (the roles `commandDescription` and `tooltip`) is a sentence in the third person singular ("Przenosi zaznaczone elementy do Kosza; {permanent} usuwa je trwale."): FileCat's descriptions are whole sentences, often with a second clause, which a verbal noun cannot carry. Microsoft's verbal noun ("Wyświetlenie menu kontekstowego") is for a description of a few words without a clause and stays allowed there |
| Messages and questions | Error: impersonal, present tense: "Nie można" + infinitive ("Nie można otworzyć pliku."), "Nie można odnaleźć …", "Za mało pamięci.", "… jest niedostępny"; never "przepraszamy". Result: impersonal -no, -to ("Skopiowano 5 plików.", "Nie znaleziono."). Progress: verbal noun ("Kopiowanie plików…"). Question: the infinitive question ("Usunąć 3 elementy?"); "Czy na pewno chcesz …?" only where the English text asks "Are you sure" |
| Gender-neutral wording | 1. Present tense instead of the past: "Nie pamiętasz hasła?" (not "Zapomniałeś hasła?").<br>2. Impersonal -no, -to: "Zapisano zmiany." (not "Zapisałeś zmiany.").<br>3. A participle on the object, or a label: "Wprowadzone hasło jest nieprawidłowe.", "Właściciel: {name}" |
| Capitalization and final punctuation | Sentence case: only the first word ("Spróbuj ponownie"). Lower case after a colon. No final period on titles, labels, buttons, menu items, column headers; a full sentence and every error message ends with a period, which stands outside a closing quotation mark |
| Ellipsis | U+2026 directly after the word, no space: "Otwórz…" |
| Quotation marks | „{name}” (U+201E, U+201D) around a file name; « » inside them. The name of an interface element has a descriptor and no quotation marks ("przycisk Anuluj") |
| Spacing and punctuation | The dash between parts of a text is the en dash with spaces, never the em dash. A no-break space after w, z, o, u, i, a ("w folderze", "pliki i foldery") and between a number and the word after it; the import writes both. A one-letter preposition never stands directly before a number placeholder, because it changes with the number as it is spoken ("z 5", but "ze 100"): write "spośród {total}" or a label. Time left is a label too ("pozostały czas: {left}"). A range of numbers: en dash without spaces ("236–238"). A hyphen in "30-procentowy", "SMS-ie". No comma before "i", "lub", "oraz". A technical term is noun + adjective ("dysk twardy", "link symboliczny"). A name is never declined: the descriptor comes first ("do folderu {name}", "plik {name}", "w systemie Windows") |
| Numbers with words | Three forms (one, few, many; 21 is many, 22 to 24 few again): "1 plik", "2 pliki", "5 plików", "21 plików", "22 pliki". The -no, -to result needs no agreement: "Skopiowano 1 plik.", "Skopiowano 5 plików." |
| Units | KB, MB, GB, TB, PB, EB (Microsoft; CLDR writes kB). "1 bajt", "2 bajty", "5 bajtów". Rate "{size}/s". s, min, godz., d |
| Key names | English names: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn. Space bar "Spacja"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N") |
| Access keys | A letter of the word: "_Plik", "Zapisz _jako…". ą ć ę ł ń ó ś ź ż only when no other letter of the text is free; never an added letter in parentheses; i, l, t, r, f last. Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Desktop: W and GNOME "Pulpit"; M "Biurko". Downloads: W "Pobrane"; M "Pobrane rzeczy". Settings: W "Ustawienia"; M "Ustawienia systemowe". File manager: W "Eksplorator plików"; M "Finder" (declined: "w Finderze"); L "Pliki". Folder: Microsoft and Apple "folder", GNOME "katalog". Home folder: M "folder domowy"; L "katalog domowy". Item: Microsoft "element", Apple "rzecz". The bin is "Kosz" on all three |
| Typed confirmation words | delete: "usuń"; replace: "zastąp"; discard: "odrzuć" |
| Pitfalls | 1. "dziennik" is the log; the journal of an operation is "dziennik operacji", the NTFS change journal "dziennik zmian"; "rejestr" is only the Windows registry.<br>2. overwrite is "nadpisać", replace is "zastąpić" (Microsoft says "zastąpić" for both).<br>3. "skrót" alone is the shortcut file; the keys are "skrót klawiaturowy"; a hash is "suma kontrolna".<br>4. "oznaczony" (marked) and "zaznaczony" (selected) differ by a prefix and are never swapped; "wybrać" is choose.<br>5. Calques: "obsługiwany" (not "wspierany"), "przeznaczony" (not "dedykowany"), "zastosować" (not "aplikować"), "usuwać" (not "kasować").<br>6. mount is "zamontować" (Microsoft's "instalować" reads as install) |
| For the reviewer to confirm | 1. remove: "wyjąć" ("Wyjmij z zestawu") is this plan's proposal; the vendors say "usunąć z …" for remove and for delete. "wykluczyć" is exclude.<br>2. The typed words carry diacritics ("usuń", "zastąp", "odrzuć"): typed with AltGr on the standard layout.<br>3. Hours: "godz." (the guide, CLDR's short form) or "h".<br>4. link: "link", "link symboliczny", "twardy link" (Microsoft) or "dowiązanie" (Unix usage).<br>5. viewer: "przeglądarka" (also a web browser) or "podgląd" |

### 5.7 Slovak (sk)

| Topic | Rule |
|---|---|
| Sources | Microsoft Slovak Localization Style Guide (2024); Microsoft Terminology Collection (Slovak); Microsoft Support and Apple Support pages; Unicode CLDR 49, locale sk. GNOME and KDE publish no Slovak user documentation, so Linux names are unverified |
| Address | vy in lower case ("Vyberte priečinok."). Never ty, never "používateľ" for the reader |
| Commands, buttons, menu items | The form depends on the element. Button and menu command: infinitive ("Uložiť", "Zrušiť", "Otvoriť…"). Tooltip: third person singular, no final period ("Uloží súbor"). A title (of a dialog, of an operation, a heading of the terminal): verbal noun ("Premenovanie súboru", "Kopírovanie 5 položiek do priečinka …"), an infinitive only where no verbal noun exists ("Uložiť ako"). A list label ends with a colon. Cancel is "Zrušiť"; Undo is "Vrátiť späť"; "Späť" alone is only the Back command of navigation |
| Messages and questions | Error: "Nedá sa" or "Nepodarilo sa" + infinitive ("Súbor sa nepodarilo otvoriť."), "… zlyhalo", "nie je k dispozícii", "Vyskytla sa chyba.". Progress: reflexive verb ("Kopírujú sa súbory…"); never "Prebieha …" before a noun, never a verbal noun; a state name of one word may be "Prebieha". Purpose: "Ak chcete …" or "Na" + verbal noun, never "Pre" + verbal noun. Question: the infinitive question ("Odstrániť 3 položky?"); "Naozaj chcete …?" only where the English text asks "Are you sure" |
| Gender-neutral wording | 1. Plural participle with vy: "Zadali ste nesprávne heslo." (never an adjective about the user: "Ste si istý/istá").<br>2. The program as "we", or a reflexive: "Odhlásili sme vás." (not "Boli ste odhlásený").<br>3. A noun label for a person: "Vlastník: {name}", "Posledná zmena: {name}" (not "Zmenil/-a: {name}") |
| Capitalization and final punctuation | Sentence case. "Kôš" and "Schránka" have a capital as Windows writes them (also "Pomocník"); "internet" has none. No final punctuation on buttons, tooltips, titles, labels, column headers; a full sentence ends with a period |
| Ellipsis | U+2026 directly after the word, no space: "Otvoriť…" |
| Quotation marks | „{name}“ (U+201E, U+201C) around a file name; ‚ ‘ inside them; never English " ". No quotation marks around the name of an interface element, which keeps its descriptor ("kliknite na tlačidlo OK") |
| Spacing and punctuation | A no-break space after k, s, v, z, o, u, a, i ("v priečinku", "súbory a priečinky") and between a number and the word after it; the import writes both. A one-letter preposition never stands directly before a number placeholder, because it changes with the number as it is spoken ("z 5", but "zo 4", "zo 7", "zo 100"): write "z celkového počtu {total}" or a label. Time left is a label too ("zostávajúci čas: {left}"). A range of numbers has spaces around the en dash ("2017 – 2021"); the inserted dash is the same; no em dash. Names of system things are declined ("do Koša", "v Prieskumníkovi"); a file name is not: the descriptor comes first ("do priečinka {name}") |
| Numbers with words | Three forms (one, few, other; 21 follows other): "1 súbor", "2 súbory", "5 súborov", "21 súborov". The verb agrees too: "Skopíroval sa 1 súbor.", "Skopírovali sa 2 súbory.", "Skopírovalo sa 5 súborov.". The way out is the label: "Skopírované súbory: 5" |
| Units | kB, MB, GB, TB, PB, EB (Microsoft Terminology and CLDR agree on kB). "1 bajt", "2 bajty", "5 bajtov". Rate "{size}/s". s, min, h, d |
| Key names | English names: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn. Space bar "Medzerník"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N") |
| Access keys | A letter of the word: "_Súbor", "Uložiť _ako…". A letter with a diacritic, a narrow letter or one with a descender only when nothing else is free. Never an added letter in parentheses; no item without an access key. Distinct within a menu or dialog (Microsoft's guide would allow a duplicate; FileCat's validator does not) |
| Platform terms that differ between Windows, macOS and Linux | Desktop: W "Pracovná plocha"; M "Plocha". Downloads: W "Stiahnuté súbory"; M "Stiahnuté". Settings: W "Nastavenia"; M "Systémové nastavenia". File manager: W "Prieskumník"; M "Finder" (declined: "vo Finderi"). Shortcut: W "odkaz"; alias: M "alias". Home folder: M "priečinok Domov". Delete: Microsoft "odstrániť", Apple "vymazať". Menu: Microsoft "ponuka", Apple "menu" |
| Typed confirmation words | delete: "odstrániť"; replace: "nahradiť"; discard: "zahodiť" |
| Pitfalls | 1. Never derived from Czech. A folder is "priečinok" ("zložka" is a component); the shortcut is "odkaz" (in Czech that word is a link); a link is "prepojenie".<br>2. permissions "povolenia" ("oprávnenia" are privileges); queue "front" and key "kláves" are masculine; viewer "zobrazovač" ("prehliadač" is a browser); read-only "iba na čítanie", not "pre čítanie".<br>3. paste "prilepiť" ("vložiť" is insert), cut "vystrihnúť", tick "začiarknuť", preview "ukážka", menu "ponuka", Help "Pomocník", "Ovládací panel" in the singular, desktop "pracovná plocha", taskbar "panel úloh", volume "zväzok".<br>4. "obnoviť" is restore only: refresh is "znova načítať", reset "obnoviť predvolené". The log is "denník", the journal "žurnál"; a report is "zostava" ("správa" is a message).<br>5. Bohemisms: "tlačidlo" (not "tlačítko"), "odporučiť" (not "doporučiť"), "počas" (not "behom"), "ide o" (not "jedná sa o"), "ak" (not "pokiaľ"), "vykonávať" (not "prevádzať"), "dostať" (not "obdržať").<br>6. "svoj" when the possessor is the subject ("Zadajte svoje heslo."); "údaje", not "dáta" |
| For the reviewer to confirm | 1. delete "odstrániť" with remove "odobrať" (Microsoft has both words for remove), or delete "vymazať" (Apple) to keep the pair apart as Czech does.<br>2. journal "žurnál" (the plan's choice, to keep it apart from the log, "denník", which is Microsoft's word for both).<br>3. move "presunúť" (Apple) against Microsoft's "premiestniť".<br>4. The Linux names "Kôš", "Súbory", "domovský priečinok": no Slovak GNOME or KDE documentation exists to check them.<br>5. access denied "Prístup bol odmietnutý." (Microsoft's verb for deny is "zamietnuť") |

#### Czech and Slovak: words that differ or mislead

Slovak is never derived from Czech, nor Czech from Slovak. The words below are where a translator who knows one
language goes wrong in the other. The forms are the glossary's; a vendor's other word is given in parentheses.

| Concept | Czech | Slovak | Trap |
|---|---|---|---|
| folder | složka | priečinok | Slovak "zložka" means component |
| shortcut (a `.lnk` file) | zástupce | odkaz | Czech "odkaz" means link |
| link, symbolic link | odkaz, symbolický odkaz | prepojenie, symbolické prepojenie | |
| delete | smazat (Windows: odstranit) | odstrániť (Apple: vymazať) | Czech "vymazat" means erase or wipe |
| remove from a list | odebrat | odobrať | |
| move | přesunout | presunúť (Microsoft: premiestniť) | |
| cut, paste | vyjmout, vložit | vystrihnúť, prilepiť | Slovak "vložiť" is insert |
| undo | vrátit zpět | vrátiť späť | The bare "Zpět", "Späť" is the Back command |
| cancel, save | zrušit, uložit | zrušiť, uložiť | Same roots, different endings |
| refresh | aktualizovat | znova načítať (Microsoft: obnoviť) | Slovak "obnoviť" is restore |
| permissions | oprávnění | povolenia | Slovak "oprávnenia" are privileges |
| log | protokol | denník | Slovak "protokol" reads as a network protocol |
| journal | žurnál | žurnál | |
| queue | fronta (feminine) | front (masculine) | Gender |
| key | klávesa (feminine) | kláves (masculine) | Gender |
| report, message | sestava, zpráva | zostava, správa | Slovak "správa" is message, report and administration |
| read-only | jen pro čtení | iba na čítanie | Not "pre čítanie" |
| viewer | prohlížeč | zobrazovač | Slovak "prehliadač" is a browser only |
| preview | náhled | ukážka | |
| menu, Help | nabídka, Nápověda | ponuka, Pomocník | |
| tick a box | zaškrtnout | začiarknuť | |
| Settings | Nastavení | Nastavenia | |
| Control Panel | Ovládací panely | Ovládací panel | Number |
| desktop, taskbar | plocha, hlavní panel | pracovná plocha, panel úloh | |
| File Explorer, the bin | Průzkumník souborů, Koš | Prieskumník, Kôš | |
| volume, drive | svazek, jednotka | zväzok, jednotka | |

Words of Czech origin that a Slovak reviewer rejects: "tlačítko" (tlačidlo), "zložka" for a folder (priečinok),
"doporučiť" (odporučiť), "zaškrtnúť" (začiarknuť), "behom" (počas), "jedná sa o" (ide o), "pokiaľ" for "if" (ak),
"nápoveda" (Pomocník).

### 5.8 Ukrainian (uk)

| Topic | Rule |
|---|---|
| Sources | Microsoft Ukrainian Localization Style Guide (2025 edition; read in part: `docs/design/localization/SOURCES.md` §3); Microsoft Terminology Collection (Ukrainian); Microsoft Support and Apple Support pages; GNOME Help and the KDE Dolphin handbook in Ukrainian (names of system things only); Unicode CLDR 49, locale uk |
| Address | ви in lower case, mostly omitted ("Виберіть папку."). Never ти. "ваш" becomes "свій" or is dropped. Never "користувач" for the reader |
| Commands, buttons, menu items | Infinitive: "Відкрити", "Зберегти як…", "Видалити", "Перейменувати". A few fixed nouns: "Друк", "Вихід", "Довідка". A menu that names a process is a verbal noun in -ння ("Редагування", "Вставлення"). A title (of a dialog, of an operation, a heading of the terminal) is a verbal noun ("Створення папки", "Копіювання 5 елементів до папки …"). Cancel is "Скасувати"; Undo is "Скасувати дію" |
| Messages and questions | Question without "do you want": "Продовжити?", "Зберегти зміни?"; "Справді …?" where the English text asks "Are you sure" ("Справді видалити файл?"). Error: "Не вдалося" + infinitive ("Не вдалося відкрити файл."); "не можна" for what is not permitted; "Сталася помилка під час …"; "Бракує пам’яті.". Result: -но, -то with the object and no agent ("Файл перейменовано."). Progress: a noun with the ellipsis ("Копіювання…") or "Триває копіювання" without it. "Please" is not translated. A verb, not a verb + verbal noun ("видалити", not "здійснити видалення") |
| Gender-neutral wording | 1. Impersonal -но, -то: "Зміни збережено.".<br>2. A verb without gender in the first person: "Я приймаю умови ліцензійної угоди." (not "Я згоден/згодна").<br>3. A label for a person: "Власник: {name}" (not "{name} змінив(-ла) файл") |
| Capitalization and final punctuation | Sentence case. No final period on titles, headings, labels, buttons, menu items, column headers; running text ends with a period. "Увага!" for Attention; "Примітка." with a period for Note. Spelling of 2019: "вебсайт", "проєкт", "пів години" |
| Ellipsis | U+2026 directly after the word, no space: "Відкрити…" |
| Quotation marks | «{name}» (U+00AB, U+00BB) around a file name; „ “ inside them. The apostrophe inside a word is U+2019 ("ім’я", "об’єкт"). The period stands outside the quotation marks |
| Spacing and punctuation | The dash between clauses is the en dash with spaces ("FileCat – це файловий менеджер."), never the em dash and never a hyphen; a range of numbers has no spaces ("15–30"). No dash after a pronoun subject. у and в, і and й, з and із change with the neighbouring sound, so a placeholder follows a descriptor: "у папці {name}", "з файлу {name}". "тощо", not "і т. д.". No slash where "або" fits |
| Numbers with words | Three forms (one, few, many; 21 is one, so that form always holds the number): "1 файл", "2 файли", "5 файлів", "21 файл", "22 файли". After 2, 3, 4 the nominative plural ("2 файли", not "2 файла"). The label is the way out: "Файлів: 5" |
| Units | КБ, МБ, ГБ, ТБ, ПБ, ЕБ in Cyrillic (Microsoft; CLDR writes кБ). "1 байт", "2 байти", "5 байтів". Rate "{size}/с". с, хв, год, дн. |
| Key names | English names: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn. Space bar "Пробіл"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N") |
| Access keys | A Cyrillic letter of the word: "_Файл", "Зберегти _як…". Not a lower-case у, р, д, ф, ц or щ (the underline is lost in their descenders) unless every other letter is taken; a word's capital first letter is always allowed, as in the example. Never an added letter in parentheses (a digit only where the label is all Latin). Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Bin: W "Кошик"; M and L "Смітник". File manager: W "Файловий провідник"; M "Finder" (not declined); L "Файли". Settings: W "Параметри"; M "Системні параметри"; GNOME "Налаштування". Home folder: M "Домівка"; L "домашня тека". Alias: M "псевдонім". Applications: M "Програми". GNOME and KDE say "тека", "вилучити", "файла"; FileCat follows Microsoft and Apple: "папка", "видалити", "файлу" |
| Typed confirmation words | delete: "видалити"; replace: "замінити"; discard: "відхилити" |
| Pitfalls | 1. Never derived from Russian. The six most frequent calques (full list: the table after this section): "відмінити" → "скасувати"; "існуючий" → "наявний"; "наступний" for "the following" → "такий", "цей"; "вірний" → "правильний"; "опція" → "параметр"; "управління" → "керування".<br>2. "вилучити" is remove from a list; delete is "видалити"; "вкладена папка", not "підпапка"; "позначити", not "відмітити".<br>3. The genitive in -у or -а is learned word by word: файлу, архіву, шляху, журналу; диска, байта, елемента, ярлика.<br>4. No agent with -но, -то ("Користувач видалив файл", not "Файл видалено користувачем"); no "є" + instrumental.<br>5. "година" is an hour and "час" is time; "вихідний" means output, so a source file is "початковий файл".<br>6. "журнал" is the log; the journal of an operation is "журнал операцій"; history is "історія" |
| For the reviewer to confirm | 1. file name: "ім’я файлу" (Microsoft) or "назва файлу" (GNOME, KDE and common usage).<br>2. settings: "параметри" (Microsoft, Apple) or "налаштування" (GNOME and common usage).<br>3. The preview state of a translation: "підготовча версія" (Microsoft); "попередня версія" also means the previous version.<br>4. symbolic link: "символьне посилання" (Microsoft) or "символічне посилання".<br>5. Retry: "Спробувати ще раз" (Microsoft's guide) or "Повторити", which is also Redo |

#### Ukrainian: Russian calques that a reviewer rejects

Ukrainian is never derived from the Russian catalog. The left column is what such a derivation produces.

| Calque (wrong) | Correct | Note |
|---|---|---|
| у якості | як | |
| співпадати | збігатися | |
| існуючий, конфліктуючі | наявний, конфліктні | Active participles in -учий, -ючий are avoided |
| наступний (for "the following") | такий, цей | "наступний" only for time and place |
| вірний, невірний | правильний, хибний, неправильний | "вірний" means faithful |
| виключення | виняток | |
| відмітити | позначити | |
| опція | параметр | |
| управління | керування | |
| знаходиться | розташований, міститься, перебуває | |
| підпапка | вкладена папка | |
| пересувати; звернути, розвернути | переміщати; згорнути, розгорнути | |
| збій | помилка, неполадка, відмова | |
| на протязі; у відповідності з; тому назад | протягом; відповідно до; тому | |
| як тільки; чим …, тим …; до тих пір, поки | щойно; що …, то …; доки | |
| приймати участь; мати місце | брати участь; бути | |
| більш докладні; занадто великий | докладніші; завеликий | |
| по сайтам | по сайтах | Locative after "по" |
| не може бути змінено | не можна змінити | |
| Файл видалено користувачем | Користувач видалив файл | No agent with -но, -то |
| є вебпрограмою | – це вебпрограма | No "є" with the instrumental |
| 2 файла | 2 файли | Nominative plural after 2 to 4 |
| відміна, відмінити | скасування, скасувати | |
| корзина, удалити, настройки | кошик or смітник, видалити, параметри | |
| вихідний файл (for "source") | початковий файл, файл-джерело | "вихідний" means output |
| любий (for "any") | будь-який | "любий" means dear |

False friends with Russian: Ukrainian "час" is time and "година" is hour (Russian "час" is hour); "год." abbreviates
hours (Russian "год" is year); "неділя" is Sunday, and a week is "тиждень". The genitive ending is looked up word by
word: файлу, каталогу, архіву, шляху, списку, розміру, журналу, but диска, байта, документа, елемента, атрибута,
сервера. A placeholder follows a descriptor ("у папці {name}", "з файлу {name}"), because "у" or "в" and "з" or
"із" depend on the next word.

### 5.9 Russian (ru)

| Topic | Rule |
|---|---|
| Sources | Microsoft Russian Localization Style Guide (2024); Microsoft Terminology Collection (Russian); Microsoft Support and Apple Support pages; GNOME Help and the KDE Dolphin handbook in Russian (names of system things only); Unicode CLDR 49, locale ru |
| Address | вы in lower case ("Выберите папку."). Never "пользователь" for the reader, never "вы должны" |
| Commands, buttons, menu items | Infinitive: "Открыть", "Сохранить как…", "Удалить", "Переименовать". The nouns "Отмена" and "Печать" as Windows has them (also "Выход", "Справка"). The Cancel button is "Отмена"; Undo is "Отменить действие". FileCat's own settings are "Настройки" |
| Messages and questions | Question: the infinitive question ("Удалить файл?"); "Вы действительно хотите …?" only where the English text asks "Are you sure". Error: "Не удалось" + infinitive ("Не удалось открыть файл."), "Не удается" for a lasting state, "Сбой" + noun, "Произошла ошибка при …"; never "нельзя"; a passive where "вы" would blame the user. Result: short passive ("Изменения сохранены."). Progress: verbal noun ("Копирование…"). A verb, not "выполнить" + noun; "этот", not "данный" |
| Gender-neutral wording | 1. Plural with вы: "Вы действительно хотите удалить выбранные элементы?".<br>2. Passive or impersonal: "Изменения сохранены.", "Не удалось сохранить изменения.".<br>3. A label for a person, and no short adjective in the first person: "Владелец: {name}", "Больше не спрашивать" (not "Я уверен") |
| Capitalization and final punctuation | Sentence case; only the first word of a name of several words has a capital. "корзина" and "рабочий стол" have a small letter in the Windows and Linux variants; the macOS variant writes "Корзина" with a capital, as Apple does. No capital after a colon. No final period on titles, labels, buttons, menu items, column headers; a full sentence ends with a period. "Внимание!" for Caution; "Примечание." with a period. The letter ё only where a word would be misread ("всё"); otherwise "еще", "удаленный" |
| Ellipsis | U+2026 directly after the word, no space: "Открыть…" |
| Quotation marks | «{name}» (U+00AB, U+00BB) around a file name; „ “ inside them |
| Spacing and punctuation | The dash between clauses is the em dash with spaces and a no-break space before it ("FileCat — файловый менеджер."); a range of numbers has the en dash without spaces ("10–20"); a hyphen is never a dash. No semicolon. A name is never declined: the descriptor comes first ("в папку «{name}»", "в формате ZIP"). The program writes numbers, the percent sign and unit spacing |
| Numbers with words | Three forms (one, few, many; 21 is one, so that form always holds the number): "1 файл", "2 файла", "5 файлов", "21 файл", "22 файла". The predicate agrees: "Скопирован 1 файл.", "Скопировано 2 файла.", "Скопировано 5 файлов.", "Удалена 1 папка.". The label is the way out: "Скопировано файлов: 5" |
| Units | КБ, МБ, ГБ, ТБ, ПБ, ЭБ in Cyrillic (Microsoft; CLDR writes кБ). "1 байт", "2 байта", "5 байт". Rate "{size}/с". с, мин, ч, дн. |
| Key names | The names printed on the keys: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn; not Microsoft's capitals and translations (CTRL, ВВОД). Space bar "Пробел"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N") |
| Access keys | A Cyrillic letter of the word: "_Файл", "Сохранить _как…". Not a lower-case д, р, у, ф, ц or щ (the underline is lost in their descenders) unless every other letter is taken; a word's capital first letter is always allowed, as in the example. Never an added letter in parentheses. Distinct within a menu or dialog |
| Platform terms that differ between Windows, macOS and Linux | Settings: W "Параметры"; M "Системные настройки"; GNOME and KDE "Параметры" (FileCat's own: "Настройки"). File manager: W "Проводник"; M "Finder" (not declined); L "Файлы". Home folder: M "личная папка"; L "домашняя папка". Alias: M "псевдоним". Applications: M "Программы". Item: Microsoft "элемент", Apple and GNOME "объект". The bin is "корзина" (macOS: "Корзина"), the desktop "рабочий стол", downloads "Загрузки" on all three |
| Typed confirmation words | delete: "удалить"; replace: "заменить"; discard: "отбросить" |
| Pitfalls | 1. "Отмена" is the Cancel button and "Отменить действие" is Undo; never "Отменить" alone on a Cancel button.<br>2. "журнал" is the log; the journal of an operation is "журнал операций"; history is "история" (Microsoft says "журнал" for all three).<br>3. "выделить" is select, "выбрать" is choose, "отметить" is mark; a check box is "установить флажок", "снять флажок".<br>4. Rejected words: "директория" (папка, каталог), "опция" (параметр), "валидный" (допустимый), "дефолтный" (по умолчанию), "линк" (ссылка), "данный" (этот).<br>5. Parts of a program are inanimate ("использовать мастер"); plurals "серверы", "драйверы".<br>6. Russian and Ukrainian are separate catalogs; neither is derived from the other |
| For the reviewer to confirm | 1. remove: "убрать" is this plan's proposal; Microsoft says "удалить" for remove and for delete.<br>2. The typed word for discard: "отбросить"; Microsoft's "отменить" is the verb of Cancel and Undo, and "сбросить" is reset.<br>3. mark: "отметить", which differs from "отменить" (cancel) by one letter, or "пометить".<br>4. symbolic link: "символьная ссылка" (Microsoft) or "символическая ссылка".<br>5. The spoken name of Enter for screen readers: "Enter" (as displayed) or "Ввод" (Microsoft, Apple) |

### 5.10 Simplified Chinese (zh-Hans)

| Topic | Rule |
|---|---|
| Sources | Microsoft Chinese (Simplified) Localization Style Guide (2024); Microsoft Terminology Collection (Chinese, Simplified); Microsoft Support and Apple Support pages for China; GNOME Help in zh_CN and the KDE UserBase page on Dolphin (names of system things only); Unicode CLDR 49, locale zh |
| Address | No pronoun wherever the meaning survives. 你 where one is needed, never 您. An instruction to the user that is a whole sentence takes 请 ("请稍候", "请再试一次"), which is the ordinary form of such a sentence in Chinese and not an added politeness; commands, buttons and menu items never do |
| Commands, buttons, menu items | A bare verb or verb + object, no subject, no particle: "打开", "另存为…", "全选", "删除", "重命名". Cancel is "取消"; Undo is "撤销" |
| Messages and questions | Error: "无法" + verb ("无法打开文件。"); "内存不足"; "未找到…"; "…不可用". Progress: "正在…" ("正在复制…"), never "…中". Result: "已" + verb ("已复制 3 个文件。"). Question: "要…吗？" ("要删除这 3 个项目吗？"); "确定要…吗？" only where the English text asks "Are you sure". Short forms: "文件名", not "文件名称" |
| Gender-neutral wording | 1. 其 instead of 他 or 她: "所有者可以更改其权限。".<br>2. The role instead of a pronoun: "该用户已锁定此文件。".<br>3. No pronoun at all: "要删除这 3 个项目吗？" |
| Capitalization and final punctuation | No letter case; a Latin name keeps its own. No bold and no italics for emphasis. No final punctuation on titles, labels, buttons, menu items, column headers; a full sentence ends with 。 |
| Ellipsis | The single character U+2026 directly after the text, never "……" and never three periods: "另存为…"; after an access key: "打开(_O)…" |
| Quotation marks | “{name}” (U+201C, U+201D) around a file name; ‘ ’ inside them; never 「」. 《》 only for titles of books and guides |
| Spacing and punctuation | Full-width ，。、：；？！ in sentences; 、 between parallel items ("ZIP、7z 和 RAR"). Parentheses are full-width in sentences and half-width around an access key. One half-width space between a Han character and a Latin letter or digit that you write yourself ("NTFS 卷"), none next to full-width punctuation or a quotation mark. Beside a placeholder write no space at all ("共{count}个文件", "将在{duration}后重试"): the program adds the space where a Han character meets a Latin letter or digit, and a value can begin or end either way ("3 分钟", "1.5 MB"). Half-width digits and Latin letters. No em dash (it looks like 一): where the English text has a dash between clauses, write a comma, a colon or parentheses; a text that keeps " - " because its English has it (terminal texts) keeps it |
| Numbers with words | One form for every number, and a measure word between the number and the noun: "1 个文件", "2 个文件", "5 个文件", "21 个文件". 个 for files, folders and items; 位 for people. No "(s)", no 们. The order may change: "正在复制第 3 个文件，共 10 个" |
| Units | KB, MB, GB, TB, PB, EB (Microsoft; CLDR writes kB). "512 字节". Rate "{size}/秒". 秒, 分钟, 小时, 天 with a space after the number ("3 分钟"), which the program writes |
| Key names | English names: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn; no 键 after an English name. Space bar "空格"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N") |
| Access keys | A Latin capital in half-width parentheses directly after the text, before an ellipsis or a colon, with no space: "文件(_F)", "打开(_O)…", "搜索(_S)：". Usually the letter of the English text. Distinct within a menu or dialog. Not shown on macOS |
| Platform terms that differ between Windows, macOS and Linux | Bin: W and L "回收站"; M "废纸篓". File manager: W "文件资源管理器"; M "访达"; L "文件". Dock: M "程序坞". Documents: W "文档"; M "文稿". Settings: W "设置"; M "系统设置". Home folder: M "个人文件夹"; L "主文件夹". Alias: M "替身". Archive: "压缩包" on all three; a compressed single file is "压缩文件" and the NTFS attribute "NTFS 压缩". Vendor spellings: copy "复制" (Apple "拷贝"), undo "撤销" (Microsoft "撤消"), account "帐户" (Apple "账户") |
| Typed confirmation words | The English words: "delete", "replace", "discard" |
| Pitfalls | 1. 属性 is properties and attributes: attributes are "文件属性". 日志 is log and journal: the journal is "操作日志".<br>2. 目标 is target and destination; 恢复 is recover, 还原 is restore; 压缩 is pack and compress.<br>3. A count needs its measure word; a number pasted in front of a noun is wrong.<br>4. Never converted mechanically to or from Traditional Chinese (文件 and 檔案, 回收站 and 資源回收筒, “ ” and 「」).<br>5. 卷 is a volume of a disk (音量 is loudness); 光标 is the cursor (游标 belongs to databases).<br>6. A missing space between Chinese and Latin text is the most visible fault; a short Chinese label can still be wider than the English |
| For the reviewer to confirm | 1. Full-width ：？！ and （） in interface sentences (the plan's decision) against Microsoft's half-width convention for software.<br>2. undo "撤销" (Apple, GNOME) against Microsoft's "撤消".<br>3. archive "压缩包" (the glossary's form; "压缩文件" is a single compressed file); pack "压缩" (or "打包").<br>4. The rate "/秒" or the Latin "/s"; a duration with a space after the number ("3 分钟") or without, as CLDR writes it.<br>5. selection "选择" (or "所选项目"); journal "操作日志" (or "恢复日志").<br>6. Controlled Folder Access: the name Windows shows in Chinese ("受控文件夹访问" in Microsoft's documentation) |

### 5.11 Hebrew (he)

| Topic | Rule |
|---|---|
| Sources | Microsoft Hebrew Localization Style Guide (2026 edition); Microsoft Terminology Collection (Hebrew); Microsoft Support and Apple Support pages for Israel; Unicode CLDR 49, locale he. GNOME and KDE publish no Hebrew user documentation, so Linux names are unverified |
| Address | No address in the gendered singular. Explanation: second person plural ("תוכלו לבחור תיקיה אחרת."). Instruction: plural imperative ("בחרו תיקיה.") or "יש ל…", "אפשר ל…" + infinitive ("יש לבחור תיקיה."). Words spelled alike for both genders are free ("שלך", "לך"). "your" is usually dropped |
| Commands, buttons, menu items | Verbal noun: "שמירה", "מחיקה", "העתקה", "שמירה בשם…". Never the masculine singular imperative ("שמור", "מחק") and never an infinitive on a control. A title is a verbal noun ("יצירת תיקיה"). Cancel is "ביטול"; Undo is "ביטול הפעולה" |
| Messages and questions | Error: "לא ניתן ל…" or "אין אפשרות ל…" ("לא ניתן לפתוח את הקובץ."); "… נכשל" or "… נכשלה" with the gender of the noun; "אינו זמין", "אינה זמינה". Progress: present tense, masculine singular, because the program is the subject ("מעתיק קבצים…"). Result: passive that agrees with the noun ("הקובץ נמחק.", "התיקיה נמחקה."). Question: "האם ל…?" with the infinitive ("האם למחוק 3 פריטים?"), never "האם ברצונך …"; "האם באמת ל…?" only where the English text asks "Are you sure" |
| Gender-neutral wording | 1. Verbal noun on a control: "מחיקה", "העתקה" (not "מחק", "מחקי").<br>2. Infinitive question or "יש ל…": "האם למחוק 3 פריטים לצמיתות?", "יש לבחור תיקיה.".<br>3. A state agrees with the thing, not with the user: "הקובץ נעול.", "אין לך הרשאה לשנות תיקיה זו." (not "אינך מורשה/מורשית") |
| Capitalization and final punctuation | No letter case; a Latin name keeps its own. No vowel points. No final period on titles, labels, buttons, menu items, column headers; every full sentence ends with a period |
| Ellipsis | U+2026 directly after the last word, no space: "שמירה בשם…" |
| Quotation marks | The straight mark U+0022 on both sides of a file name: `"{name}"`. The marks of an abbreviation are geresh U+05F3 and gershayim U+05F4, not the apostrophe and the quotation mark |
| Spacing and punctuation | A prefix letter (ב, ל, מ, ה, ו, כ, ש) before Latin text or a digit is joined with a hyphen and no space ("ב-Windows", "ל-{count} קבצים"); before a Hebrew word it is joined directly. A prefix, the article or a construct chain never touches a placeholder whose value can be a name or a Hebrew word (`name`, `text`, `msg`, `command`, `key`), nor a value that begins with a hyphen, such as a command-line option: use a label ("יעד: {name}"). Lists are the exception: the program chooses between "ו" and "ו-" by the item that follows (`FORMATTING.md` §8.3). A term or an option with a sign at its edge (".NET", "HFS+", "--ui-language") stands in `{ltr:…}`; the import writes it. The dash between parts of a sentence is the en dash with spaces; no em dash, no maqaf (U+05BE). No comma before ו. Never a direction mark: the program isolates names, paths, numbers and key names. An arrow that means "becomes" or "goes to" is written "←" where the English text has "→", and "◂" for "▸": the sentence runs from the right, and these characters are not turned around by the text layout (`FORMATTING.md` §10) |
| Numbers with words | Three forms (one, two, other): "קובץ אחד", "שני קבצים", "5 קבצים", "21 קבצים". A measured quantity keeps its digit ("2 בייטים"). 1 follows the noun; 2 is a word in its construct form. A feminine noun takes other numerals: "תיקיה אחת", "שתי תיקיות", "5 תיקיות" |
| Units | KB, MB, GB, TB, PB, EB in Latin letters, one left-to-right run with the number (Microsoft's guide; CLDR writes kB). "בייט אחד", "2 בייטים". Rate "{size}/שנ׳". שנ׳, דק׳, שע׳, ימ׳ |
| Key names | Latin names: Ctrl, Alt, Shift, Enter, Esc, Tab, Backspace, Del, Ins, Home, End, PgUp, PgDn. Space bar "רווח"; arrows ↑ ↓ ← →; chords without spaces ("Ctrl+Shift+N") |
| Access keys | A Hebrew letter of the label: the first letter of the first word, otherwise the first letter of the second word or another prominent letter: `_קובץ`, `_שמירה`. Not the last letter of a word. Never an added letter in parentheses. Distinct within a menu or dialog. They work only while the Hebrew keyboard layout is active |
| Platform terms that differ between Windows, macOS and Linux | Bin: W "סל המיחזור"; M "פח האשפה". Desktop: W "שולחן העבודה"; M "מכתבה". Clipboard: W "הלוח"; M "לוח העריכה". File manager: W "סייר הקבצים"; M "Finder". Settings: W "הגדרות"; M "הגדרות המערכת". Shortcut: W "קיצור דרך"; alias: M "קיצור". Keyboard shortcut: Microsoft "קיצור מקשים", Apple "קיצור מקלדת". Linux (unverified): "אשפה", "קבצים", "תיקיית הבית" |
| Typed confirmation words | delete: "מחיקה"; replace: "החלפה"; discard: "ויתור" |
| Pitfalls | 1. "ביטול" is Cancel; Undo is "ביטול הפעולה". "החלפה" is replace; overwrite is "דריסה".<br>2. One word for two things: "לשחזר" is recover and restore; "לוח" is the clipboard, so a panel is "חלונית"; "סמן" is the cursor and also reads as the imperative of mark; "יומן רישום" is the log, "יומן" the journal.<br>3. "{count} קבצים" is wrong for 1 and for 2; a feminine noun needs other numerals.<br>4. The construct state changes the first noun and moves the article ("תיקיית היעד", "שם הקובץ"): never a label and a noun joined at run time.<br>5. The panels keep their sides in a mirrored window: "left panel" is "החלונית השמאלית" and is at the left. Never exchange left and right; the arrow keys stay physical.<br>6. Windows itself still shows masculine imperatives ("שמור", "מחק"): the verbal nouns are deliberate, not an inconsistency |
| For the reviewer to confirm | 1. The quotation marks: straight "…" (the plan's decision), gershayim ״…״ (Apple), '…' (Microsoft) or ”…” (CLDR).<br>2. Hebrew-letter access keys only, or a Latin letter in parentheses for users who keep an English layout.<br>3. The typed words as verbal nouns ("מחיקה", "החלפה", "ויתור") or as infinitives; discard must not be "ביטול".<br>4. "בייט", "בייטים" (the plan's decision; Microsoft also has "בית", "בתים"); the rate "/שנ׳" or the Latin "/s"; "האם באמת ל…?" for "Are you sure".<br>5. Spelling "תיקיה" (Microsoft, Apple) or "תיקייה" (the Academy); device "התקן" or "מכשיר"; disk image "תמונת דיסק" or Apple's "דמות כונן" |

## 6. Safety-critical messages

### 6.1 What the mark does

A message with `"safety": true` is drafted with a second pass (§7.5), is reviewed before anything else, must be in
state Reviewed before its language can be Reviewed (rule V-15), and is never left Missing in an enabled language.

### 6.2 The test

A message is safety-critical when a wrong translation could make a person lose data, weaken protection, or approve
something they did not mean to. The converter marks a message when one of these is true:

1. It asks for confirmation of deleting, overwriting, replacing, discarding, formatting or cleaning up, or it is the
   button, choice or typed word that gives that confirmation.
2. It says whether something can be undone, recovered or restored, or where deleted items go (the Recycle Bin or
   Trash, or nowhere).
3. It belongs to elevation or permissions: a consent text, a description of what will run as administrator or
   root, a change of owner, access rules, attributes that protect a file, encryption.
4. It warns about a recovery or repair action on a journal, an interrupted operation, an archive transaction or a
   storage change, or states what such an action will keep and what it will remove.
5. It tells the user which of two things is the source and which the target of a copy, move, synchronization or
   comparison with an action.
6. It is a text of the installers or of the start-up refusal that tells the user what was or was not changed.

Cases at the edge, each decided:

| Text | Marked? |
|---|---|
| The title or key-bar label of a destructive command ("Delete…", "Delete!") | No: it names the command and confirms nothing |
| The title or heading of a destructive confirmation ("Delete permanently" as a dialog title, "DELETE PERMANENTLY" as a terminal heading) | Yes: it is the first thing the person reads before confirming |
| The Cancel button and every other choice of a destructive confirmation | Yes: test 1 covers each choice, and the second pass compares each confirming and cancelling choice |
| A hint row that holds the confirming key of such a confirmation | Yes |
| A hint row with a key whose label says what is kept, discarded or rolled back ("Keep edit", "Roll back") | Yes |
| The caption of an elevation prompt or of its refusal | Yes when it says what will or will not run; no when it is only a title |
| The title of a copy or move job ("Copy “a.txt” to D:\\Backup") | Yes: test 5 (it tells source from target) |
| A report line that says what was deleted, restored or kept | Yes: test 2 or 4 |
| A message that one harmless dialog and one destructive dialog share | Yes: a message is marked when any of its uses meets a test |

When in doubt, mark it. The mark costs a second pass and an earlier review; a missing mark costs nothing until it
costs a file.

## 7. Drafting with an AI agent

A Claude session drafts every catalog inside the repository's workflow (decision D-L62). No product text is sent
to any other service. EX14 measured this workflow on a sample (`EXPERIMENTS.md`).

### 7.1 Unit of work

One language at a time, in batches of at most 150 messages or 6,000 source words. `draft export` fills a batch
area by area and splits an area only when it alone exceeds a limit (`CONVERSION_RULES.md` §8.6). The exports
of one language, in this order; each takes the entries that are still without a text, so none is drafted
twice:

| Step | Package | Command (after `filecat-l10n draft export --language <id> --out artifacts/l10n/draft/<id>/<step>`) |
|---|---|---|
| 0 | L-D2 | Export missing complete seed IDs and import the paired results of §7.7. Supply partial seed forms as context in the first ordinary batch. |
| 1 | L-D2 | `--component FileCat.Setup`; then `--component FileCat.System`; then `--component FileCat.Native` |
| 2 | L-D2 | `--safety` |
| 3 | L-D2 | `--tier A` |
| 4 | L-D3 | `--tier B --component <name>` and `--tier C --component <name>` for each component of the part's group (main plan §7.3) |

One fresh agent drafts at most two batches or 300 messages of one language. The maintainer incorporates
accepted new terms between steps and refreshes the next exports (§7.3, rule 1). The original batch and
result files stay under `artifacts/l10n/draft/`
until the package's merge request is merged (a conflict is resolved from them, §7.4); they are not
committed.

### 7.2 Input of a batch

`filecat-l10n draft export --language <id> --component <name> --area <area> --batch 150 --out <folder>` writes one
JSON file per batch (`CONVERSION_RULES.md` §8.6 gives the file's member names and the form of the result file
that `draft import` reads). For each message it holds: the ID; the role with its convention (§4); every English variant;
each placeholder with its type and example; the note; the length limits; the safety mark; the access-key group and
the access keys already used in it; the glossary terms found in the English text with their approved translations
for the language (and per platform where they differ); the do-not-translate terms found. Once per batch it holds
the language's `STYLE.md`, its plural categories with sample numbers, the conventions of the roles (§4), the
placeholder types with their standard examples (`CATALOG_FORMAT.md` §5.2), and the description of each area in
the batch. The batch also says, for a plural message, which placeholder selects the form.

### 7.3 Drafting rules

1. Translate the meaning of the whole message for its role, not word by word. Use the glossary's term for every
   glossary concept; where the glossary has none, choose a term, use it consistently within the batch, and report
   it in the notes of the result. The drafting session adds each reported term to `lang/glossary.json`
   before the next batch is exported (an entry by the rules of `GLOSSARY.md` §1, with a form for this language;
   the other languages' forms follow when their drafts meet the word), so that the language keeps one word
   for one concept across batches.
2. Keep every placeholder. Build the sentence so that it is correct for **any** value: a name stays in the form it
   has (no case ending can be added to it), so use constructions in which a name needs none ("the file “{name}”"
   in languages with case: put the inflected common noun before the name).
3. Write every plural form as a whole sentence that is correct for all numbers of its category. Where a message
   holds a second number, phrase the sentence so that no word has to agree with that number (a nominal form:
   "Passed: {passed} of {total} files"); the plural forms follow the placeholder that the entry names.
4. Address, tone, capitalization, punctuation and quotation marks follow the language's style guide (§5).
5. Avoid forms that depend on the user's gender (§5 gives each language's patterns).
6. Respect `max` and `cells`. A hint row's items keep their order.
7. When the English text is ambiguous and the note does not settle it, translate the reading that the role makes
   most likely and write a comment that starts with `Draft note:`; do not guess silently.
8. Never copy a translation from another product's files. Terms come from the glossary; sentences are your own.
9. After a number that can have decimals (the note says so) write the unit's symbol, not a unit word that would
   have to agree with the number; or put the number after a colon.
10. A word that stands alone and would have to agree with a noun the text does not show (a state, "Observed")
    takes the form for the noun that the note names; where the note names none, use a noun or a neutral form
    and write a `Draft note:`.
11. No word that changes with a number stands directly before a number placeholder other than the one the plural
    forms follow: a one-letter preposition in Czech, Slovak and Polish ("z 5" but "ze 7"), a verb that agrees
    with the number ("zbývá 1", "zbývají 2"), a Hebrew prefix. Put a word between them that does not change
    (cs "z celkem {total}") or use a label with a colon (§5 gives each language's wording).
12. Where the right translation is the same as the English text (a name, a unit, an international word), set
    `sameAsEnglish` on the entry, and where you depart from a glossary form on purpose, name the term in
    `glossaryExceptions` (`CONVERSION_RULES.md` §8.6). The import writes the comments that the checks read; a
    `Draft note:` alone answers neither check.
13. Where no readable text fits the last step of a row, write the best row and give the reason in
    `widthException`; do not abbreviate until the words cannot be read. A reviewer confirms the exception or
    finds a shorter row (`CATALOG_FORMAT.md` §5.5).

### 7.4 Import and checks

`filecat-l10n draft import --language <id> --model <name> <result files>` writes the texts into the translation
file as Draft (flag `fuzzy`) with the comment `# Machine draft: <model>, <date>, glossary <revision>`, applies
the normalizations of `FORMATTING.md` §10, and runs the rules of `validate` on the messages of the batch. A result that does not have the batch's shape is refused
message by message, with a finding, and the entry stays as it was: a missing message, an unknown ID, a plural
result without one of the language's categories or with an empty form, a `fit` result with another number of
steps, a text where an object is expected. The tool reads UTF-8 with or without a byte order mark and UTF-16 with
one; a file it cannot read changes nothing. Every error is fixed by redrafting that message (at most three attempts). A
message that still fails stays without a text, so FileCat shows it in English; the receipt lists it with its
findings, and the drafting goes on. Where the cause is the English text or its note, that is fixed in a
merge request of its own to the source: a note may always be made clearer, and an English text changes only
by a listed rule of `CONVERSION_RULES.md` §6 or with the owner's agreement. The package stops and asks the owner when more than one message in a hundred of the step's exported messages
ends this way. Warnings are fixed, or answered with the entry's
`sameAsEnglish` or `glossaryExceptions` where that is the right answer (§7.3, rule 12), or explained in a
`Draft note:`.
After the last batch of a step, `filecat-l10n stats --language <id> --consistency` lists messages whose English
texts are equal within a role but whose translations differ, and glossary terms translated in more than one
way (`CONVERSION_RULES.md` §8.6). Each is made consistent, or the entry gets a `Draft note:` that says why it
differs; the receipt records the number of lines before and after. The list is no gate.

**When `main` moved under a drafting branch.** A translation file that conflicts is not merged by hand: take
`main`'s file, run `filecat-l10n sync`, and import the result files with their immutable originals.
Replay only when both the current source contract and the prior PO value agree with the export
(`CONVERSION_RULES.md` §8.6). Preserve a newer draft or review. Re-export and redraft source changes.

### 7.5 Second pass for safety-critical messages

For every entry of a `safety` message, a second agent with a fresh context receives the translation alone (with
its placeholders and role, without the English text, and under a running number instead of the message ID,
because an ID is made of the English words) and writes: a back-translation into English; what the user is
being asked or told; what will be changed or destroyed, and whether it can be undone; which button or word
confirms. A third agent, also with a fresh context, gets the English text and those answers, not the
translation, and compares them on four points: the action, its object, its reversibility, and the meaning of
each confirming and cancelling choice. A difference on any point is a failure, and it is one when the reader's answer on the point is wrong, missing or hedged ("presumably", "or") where the English text is plain. A second reading that the reader names but did not take is a pass with a remark, which `secondpass record` writes into the entry as a `# Draft note:` for the entry's reviewer. After a failure the drafting agent is told the point, redrafts the message, and the pass is repeated, at most three times. A message that still fails
gets no line; the receipt lists it with its three back-translations, the language cannot be enabled while
one is open, and the package asks the owner (main plan §7.3, L-D2).

The files, all under `artifacts/l10n/secondpass/<language>/` and not committed:

- `filecat-l10n secondpass export --language <id> --out <folder>` writes `items-0001.json`, … (150 items each)
  and `key.json`. An item is `{ "n": 17, "role": "question", "placeholders": { "name": { "type": "name",
  "example": "report.pdf" } }, "translation": "…" }`, with an object keyed by the plural categories for a
  plural entry. Each batch carries an opaque `exportId`. The private `key.json` has `version`, `language`,
  `exportId` and an `entries` array with `n`, `msgctxt`, `english`, `sourceFingerprint` and
  `translationFingerprint`. The source fingerprint is the canonical contract used by `draft export`.
  The translation fingerprint covers the translated forms in index order using the same canonical JSON encoding.
  `exportId` is the lowercase SHA-256 of the canonical key without that field. The reader receives only its
  numbered translation batch and opaque ID. Export entries of `safety` messages with text and no valid line.
- The second agent returns each item as `{ "n": 17, "backTranslation": "…", "asked": "…", "affected": "…",
  "undoable": "yes" | "no" | "not said", "choices": "…" }`.
- Reader and comparer results are documents with `version`, `exportId` and `items`. A comparer item contains
  `n`, `verdict` (`pass` or `fail`), `points` (the failed checks, empty for a pass), and an optional
  one-line `remark`.
- `filecat-l10n secondpass record --language <id> --key <export>/key.json --model-back <name> --model-compare <name> <verdict files>`
  verifies the key and verdict documents before writing. Reject unknown or duplicate numbers, a wrong export
  or language and malformed outcomes. Compare the source and translation fingerprints to current files. A
  stale item is rejected and re-exported. An omitted or failed item stays pending. Under the language writer
  used by draft import, check the read revisions and replace the ledger with the successful rows. Record the
  optional remark once as a Draft note. An identical current pass is a no-op.

`lang/<language>/SECOND_PASS.tsv` has the form of the review ledger (`CATALOG_FORMAT.md` §6.4): UTF-8 with LF,
no header, sorted by its first column, one line per entry, seven columns separated by tabs: the entry's
`msgctxt`, the source and translation fingerprints above, `pass`, date (`YYYY-MM-DD`, UTC), reader model
and comparer model. A source-contract change or translation edit invalidates the line. This includes human
edits of a safety message before L-D4 promotion. The release gate and L-D4 require a current pass.

### 7.6 What is recorded

Per message: the draft comment, the state, and for `safety` messages the second-pass line. Per batch, in the
package's receipt: source words, the time, the validation findings by rule before fixing, and the tokens
used, as the harness that ran the drafting agent reports them for that agent; where it reports none, the
receipt says "not measured".

### 7.7 Seeds

Some translations exist before any draft: the unit texts of `FORMATTING.md` §4.3, the list and joiner patterns
of §8.2 and §8.3 there, the rate and duration messages of §5 and §6 there, and the typed confirmation
words of `UI_AND_PLATFORMS.md` §5.6. For seeds with every form, export the missing seed IDs using
`--ids <file> --state missing`, fill the paired result and import it with `--model seed`. The ordinary
source/prior checks and validator apply. A table lacking forms (for example Hebrew units or a whole-million
form in es, fr or pt-BR) is input context for the first ordinary draft batch for the entry. The drafter returns
all forms in one result, including justified changes to the seeds. Partial seeds stay outside PO files.
Successfully imported complete seeds are Drafts and later missing-only exports skip them.

## 8. Review

### 8.1 Who and how

A reviewer is a native speaker of the language who uses a computer in it. They work in a PO editor or on a
translation server, on a branch or through a merge request (§9). They do not need a FileCat build: every entry
carries its context. A build helps for layout (§9.4).

### 8.2 Order

1. The components `FileCat.Setup`, `FileCat.System` and `FileCat.Native` (about 100 messages). When the first
   two are reviewed, the installers and system files can be admitted for the language, each kind after its
   gate (`CATALOG_FORMAT.md` §7.1, field `admit`).
2. Every `safety` message.
3. Tier A: the roles `button`, `choice`, `menuHeader`, `menuItem`, `commandTitle`, `keyBar`, `title`, `label`,
   `column`, `question`, `typedWord`, `placeholderText` and `proposedName` (the roles `installer`, `system` and
   `native` are tier A too and are covered by step 1). `CONVERSION_RULES.md` §8.6 gives the tier of every role.
4. The samples of tiers B and C: 300 messages of each, which the maintainer draws once when the review begins
   (`filecat-l10n stats --language <id> --sample 300 --tier B --seed <id>:<commit>` and the same for C, where
   `<commit>` is the first twelve digits of the commit they are drawn on) and commits as
   `lang/<id>/SAMPLE-B.tsv` and `SAMPLE-C.tsv` together with their immutable population snapshots. A tier below
   300 messages receives full current review. The reviewer gives every sampled message a verdict in the file:
   `ok`; `style` (corrected, and the text said the right thing before); or `meaning` (before the correction
   the text said something else about what happens, to what, or what the user must do). A language that is
   already Reviewed is not sampled again in later releases: what changes then is reviewed entry by entry.

### 8.3 Checklist for each entry

1. **Meaning.** The translation says what the English says, for this role and in this place (read the note).
2. **Terms.** Glossary terms are used; the operating system's own words are used for the system's things, per
   platform where they differ.
3. **Placeholders.** All present; the sentence is correct for any value (long names, names in other scripts, the
   numbers 0, 1, 2, 5, 11, 21, 100).
4. **Plural forms.** Each form is right for every number of its category.
5. **Length.** Within the limit; a hint row fits its cells; nothing essential was abbreviated away.
6. **Tone and address.** As the style guide says; no gendered form for the user.
7. **Typography.** Quotation marks, ellipsis, spaces, capitalization, final punctuation by role.
8. **Direction** (Hebrew): the sentence reads correctly with a Latin name, a path and a number in it.
9. **Access keys.** Present where the English has one, on a suitable character, unique in the group.
10. **Safety.** For a `safety` message: the action, its object, whether it can be undone, and what each choice
    does are exactly those of the English text.

Approve by clearing the fuzzy mark; where the text is wrong, correct it first. If the English text itself is unclear or
wrong, do not approve: write a comment that starts with `Review note:`. The maintainer reads these notes
(`filecat-l10n stats --language <id> --notes` lists them) and answers each: a clearer note in the source, or
a proposal to the owner to change the English text. An entry with an open review note stays unapproved, so
a `safety` or tier A message with one keeps its language in Preview.

### 8.4 Recording, and carrying a review

Before a reviewer's merge request is merged, the maintainer adds one commit to it: `filecat-l10n review record
--language <id> --reviewer <handle> --mr <reference>`, which writes the ledger lines for the entries whose fuzzy
mark the branch removed (`CATALOG_FORMAT.md` §6.4 says why before, and what the verb refuses). A reviewed
entry whose English text later changes needs review again. The one exception: when the English change is a
correction of spelling or punctuation that changes neither meaning, placeholders nor length, a maintainer may run
`filecat-l10n review carry`, which keeps the review and records who carried it.

### 8.5 From Preview to Reviewed

The language's `state` in `lang/languages.json` changes to `reviewed` in a merge request that shows the
conditions of main plan §7.3, package L-D4: from `filecat-l10n stats`, the three system components, every
`safety` message and tier A fully Reviewed; from `stats --samples`, both samples accepted (at most 6 of 300
with the verdict `meaning`; a sample that fails means the whole tier is reviewed); from `validate --language
<id> --reviewed-only`, no finding in a Reviewed entry; the layout and terminal runs of the language clean.
For Hebrew the merge request also carries the result of the reader's checks of `TESTS.md` §8.4, made on the
20 messages that `filecat-l10n stats --sample-mixed 20 --seed he:<commit>` selects. The reviewers' handles go
into the language's `reviewers` field: a handle is the name the reviewer wants shown, a real name or an
account name, 1 to 40 characters, and the reviewer's own comment in that merge request is their consent.

## 9. Contributions

### 9.1 Draft of `CONTRIBUTING.md`

> # Contributing to FileCat
>
> This file covers **translations**: new translations, corrections and reviews. For anything else, open an issue
> first.
>
> - Translations are part of FileCat's source and are licensed under the MIT License, like the rest of the
>   repository.
> - Every commit carries a sign-off line (`git commit -s`): `Signed-off-by: Your Name <address>`. With it you state
>   that you have the right to submit the work under the project's license, as the Developer Certificate of Origin
>   1.1 (https://developercertificate.org) says. A merge request without sign-offs is not merged.
> - Write translations yourself. Do not paste text from an online translation or AI service, and do not copy
>   translations from other programs or operating systems: their texts have their own licenses. Consulting a
>   vendor's published terminology to find the usual word for a concept is fine.
> - FileCat's own drafts are made with AI assistance inside the project's workflow, by its maintainers, and are
>   marked as drafts; your review is what turns a draft into a reviewed translation. The rule above is for
>   contributions, because a contributor cannot vouch for the license of text that an outside service
>   produced.
> - How the files work, the style guide for your language and the review checklist are in
>   [docs/TRANSLATING.md](docs/TRANSLATING.md).

### 9.2 Draft of `docs/TRANSLATING.md`

Package L-D5 writes the document from this appendix. Its outline, with the section each part comes from:
the introduction below; "What is translated and what is not" (§1); "How the files work" (§2); "Notes" (§3);
"Roles and their conventions" (§4); "Style guides", which is a list of links to `lang/STYLE.md` and to each
`lang/<language>/STYLE.md` (§5 itself is not copied); "Safety-critical messages" (§6); "Review" (§8); "How a
contribution travels" (§9.3); "Trying a translation in the running program" (§9.4); and "For maintainers"
(§9.5). References are rewritten by one rule: a reference to a section that the document holds becomes a
link to its heading there; a reference to another section of this appendix (§7, §10), to another appendix
or to the main plan becomes a link to that file under `docs/design/localization/` or `docs/design/`, which
stay in the repository as the specification; a rule's number (V-09) stays, with a link to
`CATALOG_FORMAT.md`. `DocsLinkTests` (`TESTS.md` §7) holds that every relative link of the two documents
leads to a file. The introduction:

> FileCat is translated in the open. Each language is either **Preview** (drafted with AI assistance, not yet
> reviewed by a native speaker) or **Reviewed**. You can help in three ways: report a wrong or awkward translation
> in an issue (give the text you saw and where); correct translations in a merge request; or become a reviewer of
> your language and work through the checklist below.

### 9.3 How a contribution travels

1. The contributor edits PO files under `lang/<language>/` and opens a merge request with signed-off commits.
2. CI runs the `localization` job: the file must parse, placeholders and plural forms must be complete, forbidden
   characters are rejected (`CATALOG_FORMAT.md` §8).
3. A maintainer checks that only `lang/<language>/` changed and that every commit carries a sign-off line
   (`git log --format="%h %(trailers:key=Signed-off-by,valueonly)" <base>..<head>` shows one for each; FileCat
   has no merge-request template, and none is added), and reads the validation report. For a reviewer of
   record the maintainer adds the ledger commit (`review record`, §8.4) to the merge request, and merges.
   A reviewer who does not use git sends the files: the maintainer commits them with the reviewer as the
   author and the reviewer's sign-off line, which the reviewer gives in writing in the merge request.
4. A change to the glossary or to a style guide is its own merge request; the tool then lists the entries that no
   longer follow it.

Nothing in this work sets up a hosted translation service. The files are in the format such services read, so one
can be added later without converting anything.

### 9.4 Trying a translation in the running program

A translator with the .NET SDK builds FileCat from their branch (`docs/BUILDING.md`) and starts it with their
language: `FileCat --ui-language <id> --data <an empty folder>`, or `filecat-tui --ui-language <id>`. The build
validates the catalogs and stops with the file and line of an error. A language that is not yet in
`lang/languages.json` is added there first (§10). There is no way to load a translation file into an installed
FileCat (decision D-L65).

### 9.5 For maintainers: keeping the translations up, and after a release

- **A change of English text needs no translation in the same merge request.** `sync` adds the new entries
  empty and marks the changed ones, and FileCat shows English for them until they are drafted.
- **Before each release's text freeze** a maintainer brings every enabled language up to date: `filecat-l10n
  draft export --language <id> --out <folder>` (it takes what is Missing or Needs review), the drafting of §7
  with its second pass for `safety` messages, and `draft import`; one merge request per release for all
  languages. The release gate then requires no Missing entry and a second-pass line for every `safety`
  entry in every enabled language, and for a Reviewed language the state rules of `CATALOG_FORMAT.md` §8,
  rule V-15: the reviewer approves what changed in tier A and in `safety` messages, or the language's state
  goes back to `preview` for that release (one line of `lang/languages.json`, stated in the release notes).
- **Commits of the project's own drafts, second passes and ledgers** are made with `git commit -s` under the
  identity of the maintainer who runs the workflow.
- **After a feature release is published**, run `filecat-l10n sync --drop-obsolete` on `main`, in a merge
  request of its own (`CATALOG_FORMAT.md` §6.2).
- **A change on a release branch** (a late English fix, a language set to `"enabled": false`) is made by the
  release's owner, or on their word, with the checks of the release process; no localization package works
  there (main plan §7.1).

## 10. Adding a language

### 10.1 The checklist

Everything happens under `lang/`. No product code changes.

1. Check §10.4: the language's script must be one FileCat supports.
2. Run `filecat-l10n language add <id>` (a BCP 47 tag in canonical case). It prints a first entry for
   `lang/languages.json` with the language's CLDR plural categories, and with `poPluralForms` when a registered
   language has the same CLDR rules. Where it leaves that field empty, write the `Plural-Forms` expression
   yourself (the gettext manual lists one for most languages; the order of the forms is the order of `plural`):
   rule V-02 proves it against the CLDR rule for every integer from 0 to 1,000,100. Add the
   entry with: `name`, `endonym` (from CLDR), `direction`, `script`, `state` `preview`, `enabled` `false`, `match`
   and `exclude` (which system tags select it; main plan §5.2 shows the pattern), `keyNames` (`en`, or a new
   table), `accessKeys` (`letter`, or `latinInParentheses` for a script whose letters the keyboard does not type
   directly), `typedLetters` (the letters the standard keyboard layout types), `typography` (the quotation
   marks and the other members of `CATALOG_FORMAT.md` §7.1 that the language needs), `sample` for a script other
   than Latin, and the platform names `windows`, `posix`, `apple`, `inno`.
3. If the language's keyboard layout types other characters than Latin letters and digits on those keys, add its
   `layoutTwins` (`UI_AND_PLATFORMS.md` §5.4).
4. If the key names differ from English, add a table to `lang/keynames.json` (`FORMATTING.md` §11).
5. Add the language to every term of `lang/glossary.json` and write `lang/<id>/STYLE.md` from the template of §5.0.
6. If Inno Setup ships no translation for the language, the installer does not offer it; a translation file from
   another source may be vendored as `lang/<id>/inno/<Name>.isl` only with its license recorded in
   `THIRD-PARTY-NOTICES.md`.
7. Run `filecat-l10n sync`. It creates the translation files with empty entries.
8. Draft the catalogs (§7), until `filecat-l10n validate` reports no error.
9. Make a test build, which embeds the language although `enabled` is still `false` (`CATALOG_FORMAT.md` §7.4),
   and run: `L10N-TESTS`; the screenshot run with the layout report
   and `FRAMES` for the language (`TESTS.md` §7).
10. Set `enabled` to `true` when the ship criteria for Preview hold (main plan §7.5.3). Review (§8) makes it
    Reviewed.

### 10.2 What the registration entry looks like

```json
{ "id": "it", "name": "Italian", "endonym": "Italiano", "direction": "ltr", "script": "Latn",
  "plural": ["one", "many", "other"], "pluralRule": "it",
  "poPluralForms": "nplurals=3; plural=(n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;",
  "state": "preview", "enabled": false,
  "match": ["it"], "keyNames": "en", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyzàèéìòù", "typography": { "quotes": ["«", "»"] },
  "windows": "it-IT", "posix": ["it"], "apple": "it", "inno": { "name": "it", "file": "compiler:Languages\\Italian.isl" } }
```

### 10.3 What must not be needed

The proof branch changes only `lang/`. Package L-C12 proves the checklist with Welsh, and package L-A8 with
the three pseudo-languages. Product code, native build definitions, installer source, workflow files and test
matrices have no language-specific additions. If step 6 vendors a new installer translation, its license
attribution is a repository notice change. A script outside §10.4's supported set needs its own design.

### 10.4 Scripts and what they need

| Script or language group | Status | What it needs beyond the checklist |
|---|---|---|
| Latin, Cyrillic | Supported (fonts and layouts measured in EX4 and EX9) | Nothing |
| Greek | Expected to behave as Cyrillic does (left to right, no shaping); not measured [assumption] | Nothing; the layout and terminal runs of step 9 are its proof |
| Hebrew | Supported from this work | Nothing; another right-to-left language in Hebrew script the same |
| Simplified Chinese | Supported | Nothing |
| Traditional Chinese | Close | A row in the font tables (`UI_AND_PLATFORMS.md` §2.6) for Traditional families; its own `match` tags (`zh-Hant`, `zh-TW`, `zh-HK`, `zh-MO`) |
| Japanese, Korean | Not in this wave | Font table rows; a check that the Han glyph forms are the language's (font fallback follows the UI language); input-method composition in FileCat's own text entry (quick search, the terminal's fields), which `UI_AND_PLATFORMS.md` §3.4 provides for the desktop and which must then be tested with those input methods; a style guide. No engine change is expected |
| Arabic-script languages (Arabic, Persian, Urdu) | Not in this wave | Joining and shaping checks in every drawn control (cell trimming must not cut a ligature; the caret and selection in mixed text); a decision on digit shapes; right-to-left is already there. The terminal cannot shape Arabic by itself, so filecat-tui would stay English or need the terminal's shaping, a design decision. All six plural categories are already implemented |
| Indic scripts (Devanagari, Bengali, Tamil, …) | Not in this wave | Shaping checks in drawn controls; taller glyphs need larger row heights in compact layouts; the terminal's cell model does not fit conjuncts, so filecat-tui would stay English |
| Thai, Lao, Khmer | Not in this wave | Line breaking needs a dictionary, which Avalonia does not have: long texts would not wrap. Stacked marks need more line height |

### 10.5 The proof set for a dry run

About forty messages, named by rule so that nobody chooses them:

1. **Plural messages.** Take the first eight plural messages of `FileCat.Core`'s `JobTitles` area in catalog
   order and give each every form. L-C12's generic `CatalogProofTests` takes the first of those IDs and uses
   `CatalogForTests.Sample` with its plural argument overridden by 0, 1, 2, 3, 6 and 10. Its input file,
   `lang/cy/proof-counts.tsv` on the proof branch, supplies the count, fixed CLDR category and expected rendered
   text from the independently chosen forms. Assert all six complete messages. Capture the count scenes and
   frames to exercise actual UI and layout. The desktop's zero-marked state leaves `TabViewModel.StatusMarked`
   empty at the baseline and the test keeps that behavior. The mechanism test proves the zero category independently
   of that UI state.
2. **Placeholders.** Walk the catalogs of `FileCat.Core` in file and message order and take a message when it
   has a placeholder type that no message taken so far has; when every type that occurs is covered, take the
   next messages in order until there are ten.
3. **Access keys.** Every item of the main menu's File menu (the access-key group `mainMenu.file`), so that
   the whole group is translated and rule V-10 judges it as it will be shown.
4. **Width steps.** The first ten messages with two or more width steps of `FileCat.Terminal`'s area
   `Session`, in catalog order.

Package L-C12 lists the resulting IDs in its receipt. The texts are written by hand, as plain Welsh as the
implementer can; they are marked as drafts, never ship and are deleted with the branch. What the proof shows
is the mechanism: six categories chosen by the CLDR rule, placeholders filled, access keys shown, steps
fitted. It does not show that the Welsh is good.

Run the File menu capture separately with `--access-keys` and the command list of §10.6. Run `native` with
`--test-languages` and verify the Welsh table name in every generated native header. For the other platform
producers, feed the L-C11 test fixture a copy of the proof entry with `state: preview`, `enabled: true`,
`windows: cy-GB`, `posix: ["cy"]` and `apple: cy`. Use the fixture registry and `--admit cy` to verify the
generated desktop and AppStream locale keys, winget locale fragment and `cy.lproj` membership. Use release
generation on the real proof registry to show that those test data do not enter a normal package. Verify
the Welsh omission from `[Languages]` because the Welsh entry has no `inno` field. The multi-language
installer generator has its separate fixture with a valid Inno language in `TESTS.md` §4.4. All fixture
outputs are scratch artifacts. The proof branch's source diff is still checked against §10.3.

### 10.6 The checklist walked through for Welsh

The executed proof is package L-C12; it needs the infrastructure of Stage A. This table is the same walk on paper,
made during planning, to show where each step lands and why none reaches product code.

| Step of §10.1 | For Welsh (`cy`) | Files touched | Why no code changes |
|---|---|---|---|
| 1 Script | Latin | none | Latin is supported (§10.4) |
| 2 Registration | `{ "id": "cy", "name": "Welsh", "endonym": "Cymraeg", "direction": "ltr", "script": "Latn", "plural": ["zero", "one", "two", "few", "many", "other"], "pluralRule": "cy", "poPluralForms": "nplurals=6; plural=(n == 0) ? 0 : (n == 1) ? 1 : (n == 2) ? 2 : (n == 3) ? 3 : (n == 6) ? 4 : 5;", "state": "test", "match": [], "keyNames": "en", "accessKeys": "letter", "typedLetters": "abcdefghijklmnopqrstuvwxyz" }` (a `test` language has no platform names, and `enabled` is not read for it). `language add` prints the categories from CLDR 49 (zero: n = 0; one: n = 1; two: n = 2; few: n = 3; many: n = 6); no registered language has Welsh's rules, so the expression is written by hand, and V-02 proves it | `lang/languages.json` | The registry is data compiled into the resource `FileCat.Languages`; the plural engine interprets the CLDR rule of any locale (`CATALOG_FORMAT.md` §7.2), and its tests already run all six categories |
| 3 Layout twins | None: the Welsh keyboard layout types Latin letters and digits | none | |
| 4 Key names | English names | none | `keyNames` points to an existing table |
| 5 Glossary and style guide | Forms for the proof set's terms; `lang/cy/STYLE.md` | `lang/glossary.json`, `lang/cy/STYLE.md` | Both are data read by the tool |
| 6 Installer | Inno Setup 6.7.1 ships no Welsh file, so the entry has no `inno` field and the installer does not offer Welsh | none | The installers' language list is generated from the registry |
| 7 `sync` | Creates `lang/cy/<Component>/<Area>.po` with empty entries | `lang/cy/**` | Generated |
| 8 Draft | The texts of §10.5, hand-written; plural messages get six forms each | `lang/cy/**` | |
| 9 Build and checks | A test build (`FileCatTestLanguages=true`) embeds `FileCat.Catalog.cy` in each assembly; `L10N-TESTS`, the screenshot run and the terminal capture run with `--ui-language cy` | none (build outputs) | The build embeds every language of the registry whose state the build admits (main plan §4.14); every untranslated message falls back to English |
| 10 Enable | Not done: the language stays `test` and never ships | none | |

The same walk for the three pseudo-languages (package L-A8) differs in steps 5, 7 and 8: they have `pseudo` set, so
the tool generates their texts and no translation file exists.

The Welsh access-key run uses the L-C12 `scene:file-menu` scene with `--scenes file-menu --access-keys`.
The scene opens the main window's File menu after the sample has loaded. Keep its screenshot and the report's
access-key column in the L-C12 receipt. Use the independent count and generator checks of §10.5 in the same receipt.
