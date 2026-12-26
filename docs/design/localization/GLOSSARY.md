# FileCat localization: glossary

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. It holds the seed of `lang/glossary.json`:
the terms that are never translated (§2), the approved translations of FileCat's vocabulary in the eleven
first-wave languages (§3), and the terms that differ between operating systems (§4). Package L-D1 writes the file
from this appendix; from then on the file is the source and this appendix is history.

Where the forms come from: a form marked `*` is the word the operating-system vendors use for the same concept in
that language (found in the sources of `SOURCES.md` §3); an unmarked form is this plan's own proposal. Every form
is a seed: the language's reviewer confirms or replaces it in the review of `TRANSLATION_GUIDE.md` §8, and a
replaced form changes the glossary first and the translations after it.

## 1. The glossary file

L-A1 initializes the glossary to `{ "version": 1, "stemCut": {}, "doNotTranslate": [], "terms": [] }`. L-D1 adds
the seed data. L-A8 exercises the full schema and term validation with its own fixture.

`lang/glossary.json`, UTF-8 without a byte order mark, LF line ends, checked by the schema
`eng/localization/glossary.schema.json` (written with the file in package L-D1) and used by rule V-12
(`CATALOG_FORMAT.md` §8). Package L-A1 creates the file with the do-not-translate list
of §2 and no terms, so that the rules that name that list (V-12, V-14, V-16, V-17) have it from the start;
package L-D1 adds the terms of §3 and §4 and writes the schema file. The code of rule V-12, for both lists,
is package L-A8's and is tested there on a fixture glossary; L-D1 adds data.

```json
{
  "version": 1,
  "stemCut": { "es": 2, "pt-BR": 2, "de": 2, "fr": 2, "cs": 2, "pl": 2, "sk": 2, "uk": 2, "ru": 2, "zh-Hans": 0, "he": 1 },
  "doNotTranslate": [
    { "term": "NTFS", "kind": "format" },
    { "term": "FileCat", "kind": "product", "note": "The product's name; never declined, never transliterated" }
  ],
  "terms": [
    {
      "id": "archive",
      "en": "archive",
      "enAlso": ["archives"],
      "pos": "noun",
      "note": "A file that holds other files (ZIP, 7z, TAR). Not a backup and not the act of archiving",
      "forms": {
        "de": [ { "text": "Archiv", "vendor": true } ],
        "cs": [ { "text": "archiv" } ]
      }
    },
    {
      "id": "recycle-bin",
      "en": "Recycle Bin",
      "pos": "noun",
      "platform": "windows",
      "note": "The Windows holding place for deleted items",
      "forms": { "de": [ { "text": "Papierkorb", "stem": "Papierkorb", "vendor": true } ] }
    }
  ]
}
```

| Field | Rule |
|---|---|
| `version` | Required. 1; a reader refuses another number |
| `stemCut` | Required: for every registered language that is neither English nor a test language, the number of letters that the default stem leaves off (below) |
| `doNotTranslate[].term` | Required. The exact spelling. Matched case-sensitively as a whole word (a letter or digit may not touch it on either side; for a term that ends in a letter, a Chinese or Hebrew character may touch it) |
| `doNotTranslate[].kind` | Required. `product`, `system`, `format`, `protocol`, `technology`, `identifier` |
| `doNotTranslate[].note` | Optional; shown to the translator |
| `terms[].id` | Required. Lower-case letters, digits and hyphens; unique; never reused for another concept. The seed's IDs follow one rule: the English term in lower case with every run of other characters as one hyphen (`symbolic-link`, `recycle-bin`); where several entries have the same English term, each of them gets a suffix, the kind for an entry of §3 (`copy-v`, `copy-n`, `filter-v`, `filter-n`) and the system for an entry of §4 (`trash-macos`, `trash-linux`, `desktop-windows`). The entry described under the table of §3 is `select-marked` |
| `terms[].en`, `enAlso` | `en` is required: the English term. An English text "contains the term" when the term occurs in it as a whole word or words, compared without regard to case, in its own form or with a regular English ending on its last word (`s`, `es`, `d`, `ed`, `ing`; a final `e` dropped before `ed` and `ing`; a final `y` as `ies` or `ied`): the tool derives these, so `enAlso` (optional) lists only other spellings and irregular forms ("chose" for "choose"). The seed has none. Where an occurrence lies inside an occurrence of a longer term of the glossary ("link" in "symbolic link", "search" in "quick search", "target" in "target panel"), it counts for the longer term only |
| `terms[].enNot` | Optional: English phrases in which the word is not this term. An occurrence of the term inside one of them does not count. The seed, from the pilot's findings [EX14]: for `back` "back up", "backed up", "roll back", "rolled back"; for `tab` "tab character", "tab characters"; for `journal` "change journal"; for `server` "Windows Server"; for `terminal` "FileCat Terminal"; for `preview` "Preview translation" |
| `terms[].pos` | Required. `noun`, `verb`, `adjective`, `phrase` (the table's n, v, adj, phr; an entry of §4 is a noun). A word that is both a verb and a noun in English ("copy", "move", "filter", "link") has one entry per part of speech. `pos` is information for the translator, shown in the batch; no rule selects an entry by it: where several entries have the same English word, a form of any of them satisfies the check |
| `terms[].note` | Required. The meaning in FileCat, and what the term is not (the table's "Meaning in FileCat"; for an entry of §4 the sentence "The name <system> gives it." with Windows, macOS or "the Linux desktops") |
| `terms[].roles` | Optional: a list of message roles. The entry then applies only to messages of those roles. It is for English words that mean something else in running text: "back" and "forward" are the navigation commands only in the roles `commandTitle`, `menuItem`, `button`, `keyBar`, `tooltip` and `accessibleName` ("roll back" in a sentence is not the Back command) |
| `terms[].platform` | Optional: `windows`, `macos` or `linux`. The entry applies to the variant of a message that is written for that system (a message that names the system's own things is a selector message over `HostSystem` or `BinKind`: `CATALOG_FORMAT.md` §5.4). The variants map to the systems by name: `windows`, `macOS` and `linux` of `HostSystem`; `recycleBin` (Windows), `macTrash` (macOS) and `trash` (Linux and other Unix) of `BinKind`. It applies also to a message without such a selector when no entry of another system, and none without a system, has the same English term: "Registry Editor", "Control Panel", "This PC" and "File Explorer" exist on one system only, so every text that names them means that system's thing |
| `terms[].forms.<language>` | Required for every registered language that is neither English nor a test language (a test checks it, not the schema, so that a proof branch with a further language stays valid): one or more approved forms, the preferred one first; each form of a table cell, also one after a semicolon, is a form of its own. `text` (required) is the dictionary form the translator sees. `stem` (optional) is what the check looks for. **Without it the stem is computed**, so that the seed needs no judgement per word: of the form's longest word (the first of several of equal length), the first n − c letters, where n is the word's length and c the language's `stemCut`, but never fewer than three letters and never fewer than half of the word ("složka" gives "slož", which also covers "složek"; "kopírovat" gives "kopírov"; "plik" gives "pli"; with a cut of 0 the whole word). An explicit `stem` is written only where the computed one proved wrong: a drafter or reviewer who meets a false warning adds it, or a further form, and the receipt lists each. `vendor` (optional, `true`) records that the form is the operating-system vendors' word for the concept; it is shown to the translator and not checked. `short` (optional, `true`) marks a form for places that count cells: it is offered and accepted only in the roles `hint` and `keyBar`, where the full form does not fit (French "journal des opérations" has 22 cells [EX14]); in running text only the forms without it count. The seed has no short form: one is added when a key row needs it |
| Any other member | An error (rule V-02): the reader knows every member it accepts |

**Rule V-12 for approved forms** (a warning): when the English text contains a term, the translation must contain
the stem of one of the term's forms for the catalog's language. A stem matches anywhere in the text, also inside a
word, compared without regard to case after NFC normalization: German "Zielordner" matches the stem "Ordn",
Czech "zkopírováno" the stem "kopírov", Hebrew "בתיקיה" the stem "תיקי". A word whose stem changes beyond
that has one form per stem (Polish "błąd" and "błędy", German "löschen" and "gelöscht"); the tables of §3 and §4 hold 96 such second forms, after a semicolon. Hebrew verbs change inside the word, so the stem of a verbal noun finds neither the present tense nor the passive: the pilot's Hebrew draft met 31 false warnings of that kind [EX14]. A Hebrew action term therefore needs up to four forms (the verbal noun, the infinitive, the present tense and the passive past); the seed has the first two, and the drafter or reviewer adds the others where a text uses them, by the rule for a false warning below (the annex of `EXPERIMENTS.md` lists the forms the pilot's draft used). A Hebrew stem is computed after a leading article ה of the word is left off, so that a name matches with and without its article. Finite verb forms that no listed stem covers produce a warning, which the translator answers
with a further form in the glossary or with the exception comment below. A term whose `forms` has no entry for the language is not checked. Where several entries match
the same English word (the verb and the noun "copy"; "hidden" as a file attribute and "hidden" by a filter), a
form of any of them satisfies the check. The reverse direction is not checked: a translation may use a glossary
word where the English text has another wording.

The pilot of EX14 showed where this check is noisy: an English word with a second sense ("hidden", "back",
"move" for the cursor, "tab" as a character) asks for the term of the first. The answers are `enNot`, a second
entry for the second sense, and, for single messages, the exception comment below. Package L-D1 writes the
`enNot` values of the table above; package L-D2 and every later translation change add further ones, and
entries for second senses, as they meet such words (the glossary has no terms before L-D1, so no earlier
package can).

A translator or reviewer who departs from the glossary on purpose writes the translator comment
`# Glossary exception: <term id>` on the entry; V-12 then skips that term for that entry. The release gate of a
Reviewed language counts the warnings that remain in its Reviewed entries, and they must be zero
(`CATALOG_FORMAT.md` §8), so every departure is either fixed, added to the glossary as a form, or visible as an
exception in the file.

**Rule V-12 for do-not-translate terms** (an error): when the English text contains the term, the translation
contains it unchanged, the same number of times. Languages that inflect nouns put the inflection on a generic noun
beside the term ("в формате ZIP", "na svazku NTFS", "w systemie Windows"); Hebrew joins a prefix with a hyphen
("ב-Windows"); Chinese puts one space between the term and a Han character.

`GlossaryTests` (package L-D1; `TESTS.md` §7 has the methods) checks that the tool's reader accepts the file,
that every do-not-translate term occurs in at least one English text of the catalogs, that every term has at
least one form for each registered language that is not a test language, that every explicit stem occurs in
its own `text`, and that the IDs are unique. Package L-D1 runs after Stage B, when the catalogs hold the
product's texts; a seed term of §2 that no English text holds then (some were found only in scripts and
packaging files) is left out of the file, and the package's receipt lists it.

## 2. Do-not-translate list

The terms below occur in FileCat's English texts today (the counts are texts of the EX1 inventory that contain the
term; a term found only in installer scripts or packaging files has no count). Settings tokens and command IDs
are not listed: they never stand in a message. A command-line option stays literal text in a message
("--elevated"), and rule V-12 requires every token that starts with `--` to occur unchanged in the translation,
so options need no entries here. An environment variable that a text names is an `identifier` entry (`TERM`,
`PATH`), added with the text; one that code supplies is a `code` placeholder (`CATALOG_FORMAT.md` §5.2).

| Kind | Terms (texts) |
|---|---|
| `product` | FileCat (953), FileCat Terminal (installer), filecat-tui (38) |
| `system` | Windows (643), macOS (103), Linux (161), WSL (17), OneDrive (9), GNOME (3), KDE, Ubuntu, Fedora, Debian, Flatpak (7), Snap (3), AppImage (3), PowerShell (3), OpenSSH (8), Git (10), .NET (14), Avalonia (4), D-Bus (9), sudo (9), pkexec (2), BitLocker (2), Microsoft Store |
| `format` | ZIP (186), ZIP64 (7), 7z (149), RAR (143), TAR (77), gzip (22), bzip2 (3), Zstandard (16), CAB (67), WIM (6), ISO (3), LZX (44), MSZIP (8), Quantum (3), Deflate (4), LZMA (2), PDF (13), PNG (6), EXIF (3), PE (5), Mach-O (2), ELF (7), JSON (15), CSV (13), HTML (11), XML (5), Markdown (18), UTF-8 (48), UTF-16 (19), ASCII (14), Unicode (16) |
| `format` (file systems) | NTFS (204), FAT (53), FAT32 (3), exFAT (23), ReFS (6), APFS (27), HFS+ (10), ext4 (35), Btrfs (17), ZFS (7), UDF (3) |
| `protocol` | SFTP (79), FTP (26), FTPS (12), SSH (38), SMB (23), NFS (6), MTP (9), TLS (9), HTTP (3) |
| `technology` | ACL (282), EFS (258), SID (41), MFT (26), USN (6), WOF (8), UNC (9), POSIX (36), AES (5), SHA-256 (48), SHA-1 (10), SHA-512 (3), MD5 (6), CRC-32 (8), UAC, GUID |
| `identifier` | HKCU (46), HKLM (11), HKEY_CURRENT_USER, REG_BINARY, regedit (2) |

Rules that go with the list:

1. **A do-not-translate term is not a forbidden word.** "ZIP archive" is translated as the language's word for
   archive with "ZIP" unchanged. "Windows" stays; "window" is translated.
2. **Trash and Recycle Bin are not on this list.** They are operating-system terms with a translation per system
   (§4).
3. **File Explorer, Settings, Control Panel, Registry Editor and the names of other system programs** are
   translated as the operating system names them in that language (§4); they are not do-not-translate terms.
4. **Abbreviations of units** are messages of the `Units` area (`FORMATTING.md` §4), not glossary terms.
5. **Key names** come from the key-name tables (`FORMATTING.md` §11) and never appear as words in a message.
6. **Finder is not on this list**, although most languages keep the name: Apple translates it in some (Simplified
   Chinese 访达), so it is a term by operating system (§4).
7. **The attribute letters** (R, H, S, A, C, E, L, P, O) never stand in a message: the program writes them, and they
   are the same in every language.
8. A new do-not-translate term is added in the commit that adds the first English text containing it.

## 3. Terms

The seed of `terms` in `lang/glossary.json`: 131 terms that are the same on every system (130 rows of the table
and the entry `select-marked` described under it), in the order in which the file lists them. A form marked `*` is the operating-system vendors' word for the concept in that language; an
unmarked form is this plan's proposal. Where a cell has several forms, the first is the dictionary form and the
others are further approved or inflected forms that the check accepts. The column "Kind" gives
the part of speech: n noun, v verb, adj adjective, phr phrase. The stems that rule V-12 matches are computed
from these forms (§1); neither this table nor the seed file writes them.

| English | Kind | Meaning in FileCat | es | pt-BR | de | fr | cs | pl | sk | uk | ru | zh-Hans | he |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| file | n | An item of the file system that holds data. Never the word for an archive | archivo* | arquivo* | Datei* | fichier* | soubor* | plik* | súbor* | файл* | файл* | 文件* | קובץ*; קבצים* |
| folder | n | A directory. The one word for it everywhere in the interface, also where a system says "directory" | carpeta* | pasta* | Ordner* | dossier* | složka* | folder* | priečinok* | папка* | папка* | 文件夹* | תיקיה* |
| subfolder | n | A folder inside another folder | subcarpeta | subpasta | Unterordner | sous-dossier | podsložka* | podfolder* | podpriečinok* | вкладена папка* | вложенная папка* | 子文件夹 | תיקיית משנה |
| file name | n | The name of a file with its extension | nombre de archivo* | nome do arquivo* | Dateiname* | nom de fichier* | název souboru* | nazwa pliku* | názov súboru* | ім’я файлу*; імені файлу* | имя файла*; имени файла* | 文件名* | שם קובץ*; שמות קבצים* |
| extension | n | The part of a file name after the last period. Not an add-on | extensión* | extensão* | Erweiterung*; Dateierweiterung* | extension* | přípona* | rozszerzenie* | prípona* | розширення* | расширение* | 扩展名* | סיומת* |
| path | n | The place of an item, written with its folders | ruta* | caminho* | Pfad* | chemin d’accès* | cesta* | ścieżka* | cesta*; ciest* | шлях* | путь* | 路径* | נתיב* |
| drive | n | A storage unit as the system shows it (a letter on Windows). Not the physical disk | unidad* | unidade* | Laufwerk* | lecteur* | jednotka* | dysk* | jednotka* | диск* | диск* | 驱动器* | כונן* |
| volume | n | A formatted storage area with one file system. Not loudness | volumen*; volúmenes* | volume* | Volume* | volume* | svazek* | wolumin* | zväzok* | том* | том* | 卷* | אמצעי אחסון* |
| device | n | Hardware that holds or reaches files (a phone, a disk, a card reader) | dispositivo* | dispositivo* | Gerät* | périphérique* | zařízení* | urządzenie* | zariadenie* | пристрій* | устройство* | 设备* | התקן |
| disk image | n | A file that holds a whole disk or volume (ISO, DMG, VHD) | imagen de disco*; imágenes de disco* | imagem de disco* | Datenträgerabbild | image disque* | obraz disku* | obraz dysku* | obraz disku* | образ диска* | образ диска* | 磁盘映像* | תמונת דיסק |
| server | n | The remote machine of a connection | servidor* | servidor* | Server* | serveur* | server* | serwer* | server* | сервер* | сервер* | 服务器* | שרת* |
| connection | n | A configured link to a server | conexión* | conexão* | Verbindung* | connexion* | připojení* | połączenie* | pripojenie* | підключення* | подключение* | 连接* | חיבור* |
| network drive | n | A share of another machine shown as a drive | unidad de red* | unidade de rede* | Netzlaufwerk* | lecteur réseau* | síťová jednotka* | dysk sieciowy* | sieťová jednotka* | мережевий диск* | сетевой диск* | 网络驱动器* | כונן רשת* |
| link | n | A symbolic or hard link in the file system. Not a hyperlink and not a Windows shortcut file | vínculo* | link* | Link | lien* | odkaz* | link* | prepojenie* | посилання* | ссылка* | 链接* | קישור* |
| symbolic link | n | A file-system entry that points to a path | vínculo simbólico* | link simbólico* | symbolischer Link | lien symbolique* | symbolický odkaz* | link symboliczny* | symbolické prepojenie* | символьне посилання* | символьная ссылка* | 符号链接* | קישור סמלי* |
| hard link | n | A second name for the same file data | vínculo físico* | link físico* | Hardlink | lien physique* | pevný odkaz* | twardy link* | pevné prepojenie* | жорстке посилання* | жесткая ссылка* | 硬链接* | קישור קשיח* |
| shortcut | n | A Windows .lnk file. Not a keyboard shortcut and not a file-system link | acceso directo* | atalho* | Verknüpfung* | raccourci* | zástupce* | skrót* | odkaz* | ярлик* | ярлык* | 快捷方式* | קיצור דרך* |
| archive | n | A file that holds other files (ZIP, 7z, TAR). Not a backup and not the act of archiving | archivo comprimido | arquivo compactado | Archiv* | archive* | archiv | archiwum* | archív* | архів* | архив* | 压缩包 | ארכיון* |
| pack | v | Put files into an archive | comprimir* | compactar* | packen*; gepackt* | compresser* | zabalit; balení | spakować*; pakowanie* | zbaliť*; baliť* | запакувати*; пакування* | упаковать* | 压缩* | דחיסה*; לדחוס* |
| unpack | v | Take files out of an archive | extraer* | extrair* | entpacken | extraire* | rozbalit | rozpakować* | rozbaliť | розпакувати* | распаковать* | 解压缩* | חילוץ*; לחלץ* |
| member | n | One file or folder stored inside an archive | entrada | entrada | Eintrag; Archiveintrag | entrée | položka archivu | element archiwum | položka archívu | елемент архіву | элемент архива | 条目 | פריט בארכיון |
| cabinet | n | A CAB archive | archivo .cab* | arquivo .cab* | CAB-Datei | fichier CAB* | soubor CAB* | plik CAB* | súbor CAB* | CAB-файл* | CAB-файл* | CAB 文件 | קובץ CAB* |
| checksum | n | A value computed from content to prove that it is unchanged | suma de comprobación* | soma de verificação* | Prüfsumme* | somme de contrôle* | kontrolní součet* | suma kontrolna* | kontrolný súčet* | контрольна сума* | контрольная сумма* | 校验和* | בדיקת סיכום* |
| signature | n | A digital signature of a file. Never a handwritten one | firma digital* | assinatura digital* | digitale Signatur* | signature numérique* | digitální podpis* | podpis cyfrowy* | digitálny podpis* | цифровий підпис* | цифровая подпись* | 数字签名* | חתימה דיגיטלית* |
| verify | v | Check content against a checksum, a signature or its source | verificar* | verificar* | überprüfen* | vérifier* | ověřit* | zweryfikować*; weryfikacja* | overiť* | перевірити* | проверить* | 验证* | אימות*; לאמת* |
| copy | v | Make a duplicate in another place | copiar* | copiar* | kopieren* | copier* | kopírovat*; zkopírovat* | kopiować*; skopiować* | kopírovať*; skopírovať* | копіювати*; скопіювати* | копировать*; скопировать* | 复制* | העתקה*; להעתיק* |
| move | v | Put an item in another place and take it away from the first | mover*; mueve* | mover* | verschieben*; verschoben* | déplacer* | přesunout*; přesouvat* | przenieść*; przenoszenie* | presunúť*; presúvať* | перемістити* | переместить* | 移动* | העברה*; להעביר* |
| rename | v | Give an item another name | cambiar nombre* | renomear* | umbenennen* | renommer* | přejmenovat* | zmienić nazwę* | premenovať* | перейменувати* | переименовать* | 重命名* | שינוי שם*; לשנות שם* |
| delete | v | Destroy an item or move it to the bin. Not "remove" | eliminar* | excluir* | löschen*; gelöscht* | supprimer* | smazat*; mazání* | usunąć* | odstrániť* | видалити* | удалить* | 删除* | מחיקה*; למחוק* |
| delete permanently | phr | Delete without the bin; it cannot be undone. The second form of a cell is the noun phrase for a title in the languages whose titles are nouns (fr, sk, uk, he); in the other languages a title is a command, and the second form is for running text | eliminar permanentemente*; eliminación permanente | excluir permanentemente; exclusão permanente | endgültig löschen*; endgültiges Löschen | supprimer définitivement*; suppression définitive | trvale smazat; trvalé smazání | trwale usunąć*; trwałe usunięcie | natrvalo odstrániť*; trvalé odstránenie | остаточно видалити*; остаточне видалення | окончательно удалить*; окончательное удаление | 永久删除* | מחיקה לצמיתות* |
| remove | v | Take an item out of a list or set; nothing is deleted. Added: the plan keeps it apart from "delete" | quitar* | remover* | entfernen* | retirer | odebrat* | wyjąć | odobrať* | вилучити* | убрать; убирать | 移除* | הסרה*; להסיר* |
| overwrite | v | Write new content over an existing file | sobrescribir* | sobrescrever | überschreiben* | écraser | přepsat* | nadpisać | prepísať; prepisovať | перезаписати | перезаписать* | 覆盖* | דריסה; לדרוס |
| replace | v | Put one item in the place of another | reemplazar* | substituir* | ersetzen* | remplacer* | nahradit* | zastąpić*; zastępowanie* | nahradiť* | замінити* | заменить* | 替换* | החלפה*; להחליף* |
| skip | v | Leave one item out and go on | omitir* | ignorar* | überspringen* | ignorer* | přeskočit* | pominąć* | preskočiť | пропустити* | пропустить* | 跳过* | דילוג*; לדלג* |
| keep both | phr | Answer to a name conflict: keep the old item and the new one under different names | conservar ambos | manter ambos | beide behalten | conserver les deux | ponechat obojí | zachować oba | ponechať oboje | зберегти обидва | сохранить оба | 保留两者 | שמירת שניהם |
| retry | v | Attempt the failed step again. Not Redo | reintentar* | tentar novamente* | erneut versuchen* | réessayer* | zkusit znovu* | spróbować ponownie* | skúsiť znova* | спробувати ще раз* | повторить попытку* | 重试* | ניסיון חוזר*; לנסות שוב* |
| cancel | v | Stop before or during an action; the Cancel button. Not Undo | cancelar* | cancelar* | abbrechen*; abgebrochen* | annuler* | zrušit* | anulować* | zrušiť* | скасувати* | отменить* | 取消* | ביטול*; לבטל* |
| pause | v | Hold a running operation | pausar* | pausar* | anhalten*; angehalten* | suspendre* | pozastavit* | wstrzymać* | pozastaviť* | призупинити* | приостановить* | 暂停* | השהיה*; להשהות* |
| resume | v | Continue a paused operation | reanudar* | retomar* | fortsetzen*; fortgesetzt* | reprendre* | pokračovat* | wznowić*; wznów* | pokračovať* | продовжити* | возобновить* | 继续* | המשך |
| undo | v | Reverse a finished action. Not Cancel | deshacer* | desfazer* | rückgängig machen* | annuler l’action | vrátit zpět*; vrácení zpět* | cofnąć* | vrátiť späť* | скасувати дію | отменить действие | 撤销* | ביטול הפעולה; לבטל את הפעולה |
| copy | n | A duplicate of a file | copia | cópia | Kopie | copie | kopie | kopia | kópia | копія | копия | 副本* | עותק* |
| source | n | Where an operation reads from | origen*; orígenes* | origem* | Quelle* | source* | zdroj* | źródło* | zdroj* | джерело* | источник* | 源* | מקור* |
| target | n | Where an operation writes to; the item a link points to | destino* | destino* | Ziel* | cible* | cíl* | cel* | cieľ*; ciele* | ціль | цель* | 目标* | יעד* |
| destination | n | The folder that receives copied or moved items | destino* | destino* | Ziel* | destination* | cíl* | lokalizacja docelowa* | cieľ*; ciele* | місце призначення* | назначение* | 目标* | יעד* |
| panel | n | One of the two file lists of the main window | panel* | painel* | Dateifenster | volet* | panel* | panel* | panel* | панель* | панель* | 面板* | חלונית* |
| source panel | n | The panel an operation reads from | panel de origen | painel de origem | Quellfenster | volet source | zdrojový panel | panel źródłowy | zdrojový panel | панель джерела | исходная панель | 源面板 | חלונית המקור |
| target panel | n | The panel an operation writes to | panel de destino | painel de destino | Zielfenster | volet cible | cílový panel | panel docelowy | cieľový panel | панель призначення | целевая панель | 目标面板 | חלונית היעד |
| tab | n | A tab of a panel. Not the Tab key | pestaña* | guia* | Tab* | onglet* | karta*; karet* | karta*; karcie* | karta*; kariet* | вкладка* | вкладка* | 标签页* | כרטיסיה* |
| workspace | n | A saved arrangement of panels, tabs and folders | área de trabajo* | espaço de trabalho* | Arbeitsbereich* | espace de travail* | pracovní prostor* | obszar roboczy* | pracovný priestor* | робоча область* | рабочая область* | 工作区* | סביבת עבודה* |
| bookmark | n | A saved place | favorito | favorito* | Lesezeichen* | signet* | záložka* | zakładka* | záložka* | закладка* | закладка* | 书签* | סימניה* |
| history | n | Where the user has been (folders, commands). Not the log and not the journal | historial* | histórico* | Verlauf*; Verläufe* | historique* | historie* | historia* | história* | історія* | история* | 历史记录* | היסטוריה* |
| item | n | A file or a folder in a list | elemento* | item* | Element* | élément* | položka* | element* | položka* | елемент* | элемент* | 项目* | פריט* |
| marked items | n | The items that the next command acts on | elementos marcados | itens marcados | markierte Elemente | éléments marqués | označené položky | oznaczone elementy | označené položky | позначені елементи | отмеченные элементы | 已标记的项目 | פריטים מסומנים |
| mark | v | Put an item into the set that the next command acts on. Not "select" | marcar* | marcar* | markieren* | marquer | označit | oznaczyć* | označiť | позначити* | отметить*; отмечено* | 标记* | סימון*; לסמן* |
| select | v | Choose a row of a list or a range of text. Not the marked set: the commands of the Mark menu that say "select" take the words for mark (see under the table). Added after the language review | seleccionar* | selecionar* | auswählen* | sélectionner* | vybrat* | zaznaczyć* | vybrať* | виділити*; виділяти* | выделить* | 选择* | בחירה; לבחור* |
| exclude | v | Leave an item out of an analysis or a search; nothing is deleted and nothing leaves a list the user made. Added after the language review: Polish and Brazilian Portuguese need it apart from remove and delete | excluir | omitir | ausschließen | exclure | vyloučit | wykluczyć | vylúčiť | виключити | исключить | 排除 | החרגה; להחריג |
| unmark | v | Take an item out of the marked set | desmarcar | desmarcar | Markierung aufheben* | retirer la marque | zrušit označení | usunąć oznaczenie | zrušiť označenie | зняти позначку | снять отметку | 取消标记 | ביטול סימון |
| selection | n | The items an operation takes (the marked items, or the item under the cursor when nothing is marked), or the selected range of a text. In a command of the Mark menu it is the marks: see `select-marked` under the table | selección* | seleção* | Auswahl* | sélection* | výběr* | zaznaczenie* | výber* | виділення* | выделение* | 选择* | בחירה |
| cursor | n | The focused row of a file list | cursor* | cursor* | Cursor* | curseur* | kurzor* | kursor* | kurzor* | курсор* | курсор* | 光标* | סמן* |
| filter | n | A rule that hides the items that do not match | filtro* | filtro* | Filter* | filtre* | filtr* | filtr* | filter* | фільтр* | фильтр* | 筛选器* | מסנן* |
| filter | v | Show only the items that match | filtrar* | filtrar* | filtern*; gefiltert* | filtrer* | filtrovat* | filtrować* | filtrovať* | фільтрувати* | фильтровать* | 筛选* | סינון*; לסנן* |
| quick search | n | Typing in a list to jump to a name | búsqueda rápida* | pesquisa rápida* | Schnellsuche* | recherche rapide* | rychlé hledání | szybkie wyszukiwanie* | rýchle vyhľadávanie* | швидкий пошук* | быстрый поиск* | 快速搜索* | חיפוש מהיר* |
| quick view | n | The content of the item under the cursor, shown in the other panel | vista rápida* | visualização rápida* | Schnellansicht* | aperçu rapide | rychlé zobrazení* | szybki podgląd* | rýchle zobrazenie* | швидкий перегляд | быстрый просмотр | 快速视图* | תצוגה מהירה* |
| viewer | n | The built-in window that shows a file's content | visor* | visualizador* | Betrachter | visionneuse* | prohlížeč* | przeglądarka | zobrazovač* | засіб перегляду* | средство просмотра* | 查看器* | מציג* |
| editor | n | The built-in or external program that changes a file's content | editor* | editor* | Editor* | éditeur* | editor* | edytor* | editor* | редактор* | редактор* | 编辑器* | עורך* |
| hex view | n | A file's bytes shown as hexadecimal numbers | vista hexadecimal | exibição hexadecimal | Hex-Ansicht | affichage hexadécimal | šestnáctkové zobrazení | widok szesnastkowy | hexadecimálne zobrazenie | шістнадцятковий перегляд | шестнадцатеричный просмотр | 十六进制视图 | תצוגה הקסדצימלית |
| compare | v | Find what differs between two files or folders | comparar* | comparar* | vergleichen* | comparer* | porovnat* | porównać* | porovnať* | порівняти* | сравнить* | 比较* | השוואה*; להשוות* |
| comparison | n | The result or the act of comparing | comparación* | comparação* | Vergleich* | comparaison* | porovnání* | porównanie* | porovnanie* | порівняння* | сравнение* | 比较* | השוואה* |
| difference | n | One place where two compared things differ | diferencia | diferença | Unterschied | différence | rozdíl | różnica | rozdiel | відмінність | различие | 差异 | הבדל |
| synchronize | v | Make one folder match another | sincronizar* | sincronizar* | synchronisieren* | synchroniser* | synchronizovat* | synchronizować* | synchronizovať* | синхронізувати* | синхронизировать* | 同步* | סינכרון*; לסנכרן* |
| search | n | Looking for files by name or content | búsqueda* | pesquisa* | Suche* | recherche* | hledání* | wyszukiwanie* | vyhľadávanie* | пошук* | поиск* | 搜索* | חיפוש* |
| search | v | Look for files by name or content | buscar* | pesquisar* | suchen*; gesucht* | rechercher* | hledat* | wyszukać* | hľadať* | шукати* | искать*; ищет* | 搜索* | חיפוש*; לחפש* |
| find | v | The Find command: start a search. Not "found" as a result | buscar* | localizar* | suchen*; gefunden* | rechercher* | najít* | znaleźć*; znajdź* | nájsť* | знайти* | найти* | 查找* | חיפוש*; לחפש* |
| result | n | One item that a search or an operation produced | resultado* | resultado* | Ergebnis* | résultat* | výsledek* | wynik* | výsledok* | результат* | результат* | 结果* | תוצאה* |
| working set | n | A named set of items collected from several folders | conjunto de trabajo | conjunto de trabalho | Arbeitssatz; Arbeitssätze | ensemble de travail | pracovní sada | zestaw roboczy | pracovná sada* | робочий набір* | рабочий набор | 工作集 | ערכת עבודה |
| operation | n | One copy, move, delete or similar job | operación* | operação* | Vorgang*; Vorgänge* | opération* | operace* | operacja* | operácia* | операція* | операция* | 操作* | פעולה* |
| queue | n | The operations that wait for their turn | cola* | fila* | Warteschlange* | file d’attente* | fronta* | kolejka* | front* | черга*; черзі* | очередь* | 队列* | תור* |
| progress | n | How far an operation has come | progreso* | progresso | Fortschritt | progression* | průběh* | postęp* | priebeh* | перебіг виконання* | ход выполнения* | 进度* | התקדמות* |
| time left | n | The estimated time until an operation ends | tiempo restante | tempo restante | verbleibende Zeit | temps restant | zbývající čas | pozostały czas | zostávajúci čas | залишилося | оставшееся время | 剩余时间 | הזמן שנותר |
| log | n | The program's diagnostic record. Added: the plan keeps it apart from "journal" and "history" | registro* | log* | Protokoll* | journal* | protokol* | dziennik* | denník* | журнал* | журнал* | 日志* | יומן רישום* |
| journal | n | The record of an operation that is used for recovery. Not the log | diario* | diário* | Journal* | journal des opérations | žurnál | dziennik operacji | žurnál | журнал операцій | журнал операций | 操作日志 | יומן* |
| recovery | n | Bringing back deleted files or finishing an interrupted operation | recuperación* | recuperação* | Wiederherstellung* | récupération* | obnovení* | odzyskiwanie* | obnovenie* | відновлення* | восстановление* | 恢复* | שחזור* |
| recover | v | Bring back deleted files or finish an interrupted operation | recuperar* | recuperar* | wiederherstellen*; wiederhergestellt* | récupérer* | obnovit* | odzyskać* | obnoviť* | відновити* | восстановить* | 恢复* | שחזור*; לשחזר* |
| deleted files | n | Files that were deleted and may be recovered | archivos eliminados | arquivos excluídos | gelöschte Dateien | fichiers supprimés | smazané soubory | usunięte pliki | odstránené súbory | видалені файли | удаленные файлы | 已删除的文件 | קבצים שנמחקו |
| properties | n | The facts about an item (size, dates, owner), and the window that shows them | propiedades* | propriedades* | Eigenschaften* | propriétés* | vlastnosti* | właściwości* | vlastnosti* | властивості* | свойства* | 属性* | מאפיינים* |
| attributes | n | The flags of a file (read-only, hidden, system, archive) | atributos* | atributos* | Attribute* | attributs* | atributy* | atrybuty* | atribúty* | атрибути* | атрибуты* | 文件属性 | תכונות* |
| read-only | adj | The attribute or state that forbids changes | solo lectura* | somente leitura* | schreibgeschützt* | en lecture seule* | jen pro čtení* | tylko do odczytu* | iba na čítanie* | лише для читання* | только для чтения* | 只读* | לקריאה בלבד* |
| hidden | adj | The attribute that hides an item from normal listings | oculto* | oculto* | versteckt* | caché* | skrytý* | ukryty* | skrytý* | прихований* | скрытый* | 隐藏* | מוסתר* |
| permissions | n | What users and groups may do with an item | permisos* | permissões* | Berechtigungen* | autorisations* | oprávnění* | uprawnienia* | povolenia* | дозволи* | разрешения* | 权限* | הרשאות* |
| owner | n | The account that owns an item | propietario* | proprietário* | Besitzer* | propriétaire* | vlastník* | właściciel* | vlastník* | власник* | владелец* | 所有者* | בעלים* |
| group | n | A group of accounts | grupo* | grupo* | Gruppe* | groupe* | skupina* | grupa* | skupina* | група* | группа* | 组* | קבוצה* |
| access rule | n | One entry of an access control list | regla de acceso | regra de acesso | Zugriffsregel | règle d’accès | pravidlo přístupu | reguła dostępu | pravidlo prístupu | правило доступу | правило доступа | 访问规则 | כלל גישה |
| inheritance | n | Permissions that come from the parent folder | herencia* | herança* | Vererbung* | héritage* | dědičnost* | dziedziczenie* | dedičnosť* | успадкування* | наследование* | 继承* | ירושה* |
| administrator | n | An account with full rights on the machine | administrador* | administrador* | Administrator* | administrateur* | správce* | administrator* | správca* | адміністратор* | администратор* | 管理员* | מנהל מערכת* |
| run as administrator | phr | Start with the rights of an administrator | ejecutar como administrador* | executar como administrador* | als Administrator ausführen* | exécuter en tant qu’administrateur* | spustit jako správce* | uruchomić jako administrator* | spustiť ako správca* | запустити від імені адміністратора* | запустить от имени администратора* | 以管理员身份运行* | הפעלה כמנהל מערכת* |
| elevation | n | Getting administrator rights for one action | elevación* | elevação* | erhöhte Rechte* | élévation* | zvýšení oprávnění* | podniesienie uprawnień* | zvýšenie oprávnení | підвищення прав | повышение прав* | 提升* | העלאת רמת הרשאה* |
| extended attributes | n | Named data attached to a file (xattr) | atributos extendidos | atributos estendidos | erweiterte Attribute | attributs étendus | rozšířené atributy | atrybuty rozszerzone | rozšírené atribúty | розширені атрибути | расширенные атрибуты | 扩展属性 | תכונות מורחבות |
| alternate data stream | n | A named stream of an NTFS file | flujo de datos alternativo | fluxo de dados alternativo | alternativer Datenstrom | flux de données alternatif | alternativní datový proud | alternatywny strumień danych | alternatívny prúd údajov | альтернативний потік даних | альтернативный поток данных | 备用数据流 | זרם נתונים חלופי |
| encryption | n | Protecting content with a key | cifrado* | criptografia* | Verschlüsselung* | chiffrement* | šifrování* | szyfrowanie* | šifrovanie* | шифрування* | шифрование* | 加密* | הצפנה* |
| compression | n | Storing content in less space | compresión* | compactação* | Komprimierung* | compression* | komprese* | kompresja* | kompresia* | стискання* | сжатие* | 压缩* | דחיסה* |
| disk usage | n | How much space folders and files take | uso del disco | uso do disco | Speicherbelegung | utilisation du disque | využití disku | użycie dysku | využitie disku | використання диска | использование диска | 磁盘使用情况 | שימוש בדיסק |
| analysis | n | An examination of folders, for example of their sizes | análisis* | análise* | Analyse* | analyse* | analýza* | analiza* | analýza* | аналіз | анализ* | 分析* | ניתוח* |
| report | n | The written result of an operation or an analysis | informe* | relatório* | Bericht* | rapport* | sestava* | raport* | zostava* | звіт* | отчет* | 报告* | דוח* |
| settings | n | FileCat's own settings. A system's settings program is a platform term | configuración* | configurações* | Einstellungen* | paramètres* | nastavení* | ustawienia* | nastavenia* | параметри* | настройки* | 设置* | הגדרות* |
| theme | n | A set of colors for the interface | tema* | tema* | Design* | thème* | motiv* | motyw* | motív* | тема* | тема* | 主题* | ערכת נושא* |
| appearance | n | How the interface looks: theme, fonts, density | apariencia | aparência* | Erscheinungsbild* | apparence* | vzhled* | wygląd* | vzhľad* | вигляд* | оформление* | 外观* | מראה* |
| keyboard shortcut | n | A key or chord that runs a command | combinación de teclas* | atalho de teclado* | Tastenkombination* | raccourci clavier* | klávesová zkratka* | skrót klawiaturowy* | klávesová skratka* | сполучення клавіш* | сочетание клавиш* | 快捷键* | קיצור מקשים* |
| key binding | n | The assignment of a key or chord to a command | asignación de teclas | associação de teclas* | Tastenzuordnung* | combinaison de touches* | přiřazení kláves | powiązanie klawiszy* | priradenie klávesov | призначення клавіш | назначение клавиш | 键绑定* | הקצאת מקשים |
| command | n | A named action of the program | comando* | comando* | Befehl* | commande* | příkaz* | polecenie* | príkaz* | команда* | команда | 命令* | פקודה* |
| command line | n | The line where a command is typed for the shell | línea de comandos* | linha de comando* | Befehlszeile* | ligne de commande* | příkazový řádek* | wiersz polecenia* | príkazový riadok* | командний рядок* | командная строка* | 命令行* | שורת פקודה* |
| terminal | n | A text terminal or terminal window | terminal* | terminal* | Terminal* | terminal* | terminál* | terminal* | terminál* | термінал* | терминал* | 终端* | מסוף* |
| preview | n | The state of a translation that is drafted and not yet reviewed. Not a preview of content | versión preliminar* | versão prévia* | Vorschau* | préversion* | předběžná verze | wersja zapoznawcza* | predbežná verzia | підготовча версія* | предварительная версия* | 预览版* | גרסה מוקדמת |
| reviewed | adj | The state of a translation that a person has checked | revisado | revisado | geprüft | révisé | zkontrolováno | sprawdzone | skontrolované | перевірено | проверено | 已审阅 | נבדק |
| language | n | A language of the interface | idioma* | idioma* | Sprache* | langue* | jazyk* | język* | jazyk* | мова* | язык* | 语言* | שפה*; שפות* |
| restart | v | Close the program and start it again | reiniciar* | reiniciar* | neu starten* | redémarrer* | restartovat* | uruchomić ponownie* | reštartovať* | перезапустити* | перезапустить* | 重启* | הפעלה מחדש*; להפעיל מחדש* |
| warning | n | A message about a risk | advertencia* | aviso* | Warnung* | avertissement* | upozornění* | ostrzeżenie* | upozornenie* | попередження | предупреждение* | 警告* | אזהרה |
| error | n | A message about something that went wrong | error* | erro* | Fehler* | erreur* | chyba* | błąd*; błędy* | chyba*; chýb* | помилка* | ошибка* | 错误* | שגיאה* |
| details | n | More information on demand | detalles* | detalhes* | Details* | détails* | podrobnosti* | szczegóły* | podrobnosti* | відомості* | подробности* | 详细信息* | פרטים* |
| unknown | adj | A value that could not be determined | desconocido* | desconhecido* | unbekannt* | inconnu* | neznámý* | nieznany* | neznámy* | невідомий* | неизвестный* | 未知* | לא ידוע* |
| unavailable | adj | Something that exists but cannot be used now | no disponible* | não disponível* | nicht verfügbar* | non disponible* | nedostupný* | niedostępny* | nedostupný* | недоступний* | недоступный* | 不可用* | לא זמין* |
| not supported | phr | Something this system, format or version cannot do | no compatible | sem suporte | nicht unterstützt | non pris en charge | nepodporovaný*; není podporováno* | nieobsługiwany | nepodporovaný; nie je podporované | не підтримується | не поддерживается | 不支持 | לא נתמך |
| access denied | phr | The system refused the operation for lack of rights | acceso denegado | acesso negado | Zugriff verweigert* | accès refusé | přístup byl odepřen | odmowa dostępu | prístup bol odmietnutý | відмовлено в доступі | отказано в доступе | 拒绝访问 | הגישה נדחתה |
| not found | phr | The named item does not exist | no se encuentra* | não encontrado* | nicht gefunden* | introuvable* | nenalezeno; nebyl nalezen | nie znaleziono | nenájdené; nepodarilo sa nájsť | не знайдено | не найдено | 未找到* | לא נמצא |
| already exists | phr | An item with that name is there | ya existe | já existe | bereits vorhanden* | existe déjà | už existuje | już istnieje | už existuje | уже існує* | уже существует | 已存在* | כבר קיים |
| refresh | v | Read a listing again. Added: the plan keeps it apart from "restore" and "reset" | actualizar* | atualizar* | aktualisieren* | actualiser* | aktualizovat* | odświeżyć* | znova načítať | оновити* | обновить* | 刷新* | רענון*; לרענן* |
| restore | v | Put something back as it was (from the bin, from a backup, a previous version). Added | restaurar* | restaurar* | wiederherstellen*; wiederhergestellt* | restaurer* | obnovit* | przywrócić* | obnoviť* | відновити* | восстановить* | 还原* | שחזור*; לשחזר* |
| reset | v | Return settings to their defaults. Added | restablecer* | redefinir* | zurücksetzen*; zurückgesetzt* | réinitialiser* | resetovat* | resetować*; zresetować* | obnoviť predvolené | скинути* | сбросить* | 重置* | איפוס*; לאפס* |
| back | phr | The navigation command that returns to the folder shown before. Not Undo. Added: the plan keeps it apart from "undo" | atrás* | voltar* | zurück* | précédent; retour* | zpět* | wstecz* | späť* | назад* | назад* | 返回* | הקודם* |
| forward | phr | The navigation command that goes on again after Back. Added with "back" | adelante* | avançar* | vorwärts* | suivant* | vpřed* | dalej* | dopredu* | уперед*; вперед* | вперед* | 前进 | הבא |
| clipboard | n | The system's place for cut and copied data | Portapapeles* | área de transferência* | Zwischenablage* | Presse-papiers* | schránka* | schowek* | Schránka* | буфер обміну* | буфер обмена* | 剪贴板* | הלוח*; לוח העריכה* |

**The entry `select-marked`** has no row of its own because it reuses forms. `en` "select"; `enAlso` "unselect",
"selection"; `pos` `verb`; `roles` `commandTitle`, `menuItem`, `commandDescription`, `keyBar`; `forms`: for every
language, the forms of `mark` followed by the forms of `marked items`; `note`: "The commands of the Mark menu.
English says select, FileCat means mark: the command acts on the marked items." Twelve commands are concerned
[code: `CommandRegistry.cs`, the constants `CommandIds.Mark…`]: "Select by mask…", "Unselect by mask…", "Invert
selection (files)", "Invert selection (files and folders)", "Select all", "Select all once the listing is
complete", "Unselect all", "Select same extension", "Unselect same extension", "Select same name", "Unselect
same name" and "Restore previous selection". Their titles and descriptions get the note "acts on the marked
items" when package L-B2 converts them (`CONVERSION_RULES.md` §2.5). In those roles the check accepts a form of
`select-marked` or of `select`, because a viewer's "Select all" selects text; the note tells the translator which.

### 3.1 Words that must stay apart

Where one word of a language could cover two of FileCat's concepts, the glossary fixes a different form for
each. A translation that merges a pair is a review finding (`TRANSLATION_GUIDE.md` §8.3).

1. **cancel / undo.** One verb in four languages. The Cancel button is the bare word; Undo always carries its object
   or the word for "action". fr: Annuler / Annuler l’action (or "Annuler la copie"). uk: Скасувати / Скасувати дію.
   ru: Отмена (the button; the verb is отменить) / Отменить действие. he: ביטול / ביטול הפעולה. Two words
   elsewhere: es Cancelar / Deshacer; pt-BR Cancelar / Desfazer; de Abbrechen / Rückgängig; cs Zrušit / Vrátit zpět;
   sk Zrušiť / Vrátiť späť; pl Anuluj / Cofnij; zh-Hans 取消 / 撤销.
2. **back / undo.** The Back command of navigation and Undo never share a label. cs: Zpět / Vrátit zpět. sk: Späť /
   Vrátiť späť. In both, Undo is never the bare word. es Atrás / Deshacer; pt-BR Voltar / Desfazer; de Zurück /
   Rückgängig; fr Retour / Annuler l’action; pl Wstecz / Cofnij; uk Назад / Скасувати дію; ru Назад / Отменить
   действие; zh-Hans 返回 / 撤销; he הקודם / ביטול הפעולה.
3. **file / archive / compressed file.** es: archivo / archivo comprimido. pt-BR: arquivo / arquivo compactado.
   zh-Hans: 文件 / 压缩包. Never the bare word for an archive. The product also has a compressed single file that
   is not an archive ("{outer} is a compressed file and holds exactly one file") and the NTFS attribute. Those
   are: es "archivo individual comprimido", "comprimido por NTFS"; pt-BR "arquivo individual compactado",
   "compactado pelo NTFS"; zh-Hans "压缩文件", "NTFS 压缩". Two words elsewhere (de Datei / Archiv; fr fichier / archive; cs
   soubor / archiv; pl plik / archiwum; sk súbor / archív; uk файл / архів; ru файл / архив; he קובץ / ארכיון).
4. **delete / remove.** Vendors: one word in fr (supprimer), cs (odstranit), pl (usunąć), ru (удалить); in sk
   Microsoft has odstrániť for both and odobrať for remove. Chosen: fr supprimer / retirer; cs smazat / odebrat; sk
   odstrániť / odobrať; pl usunąć / wyjąć ("Wyjmij z zestawu"; "wykluczyć" is the word for exclude); ru удалить /
   убрать. Two vendor words elsewhere: es eliminar /
   quitar; pt-BR excluir / remover; de löschen / entfernen; uk видалити / вилучити; zh-Hans 删除 / 移除; he מחיקה /
   הסרה.
5. **log / journal / history.** Vendors: one word for log and journal in fr (journal), pl (dziennik), sk (denník),
   uk (журнал), zh-Hans (日志), and in ru (журнал) for history as well. Chosen: fr journal / journal des opérations /
   historique; pl dziennik / dziennik operacji / historia (the NTFS change journal is "dziennik zmian"); sk denník
   / žurnál / história; uk журнал / журнал операцій / історія; ru журнал / журнал операций / история; zh-Hans 日志 /
   操作日志 / 历史记录. Three words elsewhere: es registro / diario / historial; pt-BR log / diário / histórico; de
   Protokoll / Journal / Verlauf; cs protokol / žurnál / historie; he יומן רישום / יומן / היסטוריה.
6. **link / shortcut.** de: the vendors say Verknüpfung for both; chosen Link (symbolischer Link, Hardlink) /
   Verknüpfung. Two words elsewhere: es vínculo / acceso directo; pt-BR link / atalho; fr lien / raccourci; cs odkaz
   / zástupce; pl link / skrót; sk prepojenie / odkaz; uk посилання / ярлик; ru ссылка / ярлык; zh-Hans 链接 /
   快捷方式; he קישור / קיצור דרך. A false friend between two catalogs: sk "odkaz" is the shortcut, cs "odkaz" is
   the link.
7. **shortcut / keyboard shortcut.** The bare word is the shortcut file; the keys always carry their second word.
   pt-BR atalho / atalho de teclado; fr raccourci / raccourci clavier; pl skrót / skrót klawiaturowy; he קיצור דרך /
   קיצור מקשים (the macOS alias is קיצור).
8. **properties / attributes.** zh-Hans: the vendors say 属性 for both; chosen 属性 / 文件属性 (extended attributes:
   扩展属性). Two words elsewhere (he מאפיינים / תכונות).
9. **overwrite / replace.** Vendors: one word in pt-BR (substituir), fr (remplacer), pl (zastąpić), he (החלפה).
   Chosen: pt-BR sobrescrever / substituir; fr écraser / remplacer; pl nadpisać / zastąpić; he דריסה / החלפה.
10. **copy (verb) / copy (noun).** Two words in every language: es copiar / copia; pt-BR copiar / cópia; de kopieren
    / Kopie; fr copier / copie; cs kopírovat / kopie; pl kopiować / kopia; sk kopírovať / kópia; uk копіювати /
    копія; ru копировать / копия; zh-Hans 复制 / 副本; he העתקה / עותק (the verbal noun העתקה is the act, never the
    duplicate).
11. **refresh / restore / reset.** sk: Microsoft says obnoviť for all three; chosen znova načítať / obnoviť /
    obnoviť predvolené. cs: aktualizovat / obnovit / resetovat.
12. **retry / redo** (Redo is not in the table). de "Wiederholen", uk "Повторити" and ru "Повторить" serve both at
    the vendors. Chosen for retry: de erneut versuchen; uk спробувати ще раз; ru повторить попытку.
13. **mark / select.** Vendor German says markieren and vendor Russian выделить where English says select. Chosen
    for mark: de markieren (select: auswählen); ru отметить (select: выделить); pl oznaczyć (select: zaznaczyć); cs
    označit (select: vybrat); sk označiť (select: vybrať). The twelve commands of the Mark menu that say "select"
    in English take the words for mark ("Alles markieren", "Označit vše", "Отметить все"): the entry
    `select-marked` above.
14. **settings / the system's Settings program.** ru: FileCat's own are Настройки; the Windows program is Параметры
    (§4).
15. **log / Registry.** es: "registro" is the log, "Registro" with a capital the Windows registry (Editor del
    Registro). he: יומן רישום is the log, רישום the registry.
16. **panel / clipboard and cursor / mark** in Hebrew. לוח is the clipboard, so the panel is חלונית. סמן is the cursor
    and also reads as an imperative of mark, so mark is the verbal noun סימון.
17. **forward / next and back / previous.** fr: Forward and Next are both "Suivant" at the vendors; he: Forward and
    Next are הבא, Back and Previous הקודם. The navigation commands are the bare words (fr Suivant; he הבא, הקודם);
    next and previous always carry their noun ("Onglet suivant", "Différence suivante"; "הכרטיסיה הבאה"), as item 1
    does for cancel and undo.
18. **mark / bookmark.** es and pt-BR: the Mark menu is "Marcar", so a bookmark is not "marcador" (the thing that
    marks). Both: Marcar / Favoritos ("Favoritos…", "Ir al favorito 3").
19. **remove / exclude / delete.** pl: wyjąć / wykluczyć / usunąć. pt-BR: "excluir" is the vendors' word for
    delete, so exclude is "omitir" (remover / omitir / excluir).
20. **panel / scope.** de: the vendors say "Bereich" for pane and for scope and range; the panel is
    "Dateifenster" ("Quellfenster", "Zielfenster"), and "Bereich" stays free for scope.

Accepted: one word for two terms, because the languages make no difference and the object shows the meaning.

- target / destination: es destino; pt-BR destino; de Ziel; cs cíl; sk cieľ; zh-Hans 目标; he יעד.
- recover / restore: de wiederherstellen; cs obnovit; sk obnoviť; uk відновити; ru восстановить; he שחזור.
- search (verb) / find: es buscar; de suchen; fr rechercher; he חיפוש.
- pack / compression, one word family because an archive is "compressed": es comprimir, compresión; pt-BR compactar,
  compactação; fr compresser, compression; zh-Hans 压缩; he דחיסה.
- compare / comparison and recover / recovery: zh-Hans 比较, 恢复; he השוואה, שחזור.

### 3.2 Terms the pilot showed to be missing

The seed has no entry for the words on which every failure of the pilot's second pass and most of its remarks turned [EX14]. They are entries of the glossary from package L-D1 on. This plan gives their meaning and where they apply; their forms in the eleven languages are not in the seed: package L-D1 drafts them with the first batch that meets them (`TRANSLATION_GUIDE.md` §7.3, the path for a new term), and until a language has a form, rule V-12 does not check the term there.

| ID | English | Meaning in FileCat | Applies to the roles |
|---|---|---|---|
| `keep` | keep | The pending edit, the item or the leftover stays; nothing is lost. The opposite of Discard and of Delete | `hint`, `button`, `choice`, `status` |
| `discard` | discard | Throw a pending edit or an unsaved change away. Not Delete, which removes a file, and not Cancel | `hint`, `button`, `choice`, `typedWord`, `status` |
| `roll-back` | roll back | Return what an unfinished save or change has written to its state before. Not Refresh and not Back | `hint`, `button`, `choice`, `status` |
| `review` | review | The page that shows what a destructive action will do, before it is confirmed; to look at it. Not Check and not Verify | `hint`, `button`, `title`, `status` |
| `commit` | commit | Write a finished edit into the archive. Not Confirm | `hint`, `button`, `choice`, `status` |
| `end` | end | Stop a running program at once, as End task does. Not the Finish of an installer | `installer`, `button` |
| `hidden-view` | hidden | Left out of the list by a filter or a view setting. Not the file attribute Hidden | every role |
| `back-esc` | back | The Esc label of a terminal page: leave the page. Not the Back command of folder history | `hint` |

Two entries of §3 get a `short` form for places that count cells, drafted the same way: `journal` and `path` (the French draft pressed "journal des opérations" into a key row).

Five names of §4 are missing for the same reason, and package L-D1 adds their rows by the method of that section (the system vendor's published name, recorded in `SOURCES.md` §3): Controlled folder access, junction, resource fork, sign out, online-only file. Until a row has a language's name, a draft that needs it carries a `Review note:`.

## 4. Terms by operating system

The names of the systems' own things. An entry applies to the variant of a message that is written for that
system (`windows`, `macos`, `linux`). W, M and L mark the system; a concept that has no row for a system does not
exist there or is never named by FileCat on it. The table shows each name as it is written inside a sentence;
the check ignores case. Czech writes "koš" in lower case inside a sentence in every variant and with a capital
only where the name stands alone (a list row, a title). Russian writes "корзина" and "рабочий стол" in lower
case in the Windows and Linux variants and "Корзина" with a capital in the macOS variant, as the vendors do.
Slovak keeps the capital ("Kôš").

| Concept | System | es | pt-BR | de | fr | cs | pl | sk | uk | ru | zh-Hans | he |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Recycle Bin | W | Papelera de reciclaje* | Lixeira* | Papierkorb* | Corbeille* | koš* | Kosz* | Kôš*; Koša* | Кошик* | корзина* | 回收站* | סל המיחזור* |
| Trash | M | Papelera*; Basurero* | Lixo* | Papierkorb* | Corbeille* | koš* | Kosz* | Kôš*; Koša* | Смітник* | Корзина* | 废纸篓* | פח האשפה* |
| Trash | L | Papelera* | Lixeira* | Papierkorb* | Corbeille* | koš* | Kosz* | Kôš; Koša | Смітник* | корзина* | 回收站* | אשפה |
| File Explorer | W | Explorador de archivos* | Explorador de Arquivos* | Datei-Explorer* | Explorateur de fichiers* | Průzkumník souborů* | Eksplorator plików* | Prieskumník* | Файловий провідник* | Проводник* | 文件资源管理器* | סייר הקבצים* |
| Finder | M | Finder* | Finder* | Finder* | Finder* | Finder* | Finder* | Finder* | Finder* | Finder* | 访达*; Finder | Finder* |
| Files | L | Archivos* | Arquivos* | Dateien* | Fichiers* | Soubory* | Pliki* | Súbory | Файли* | Файлы* | 文件* | קבצים |
| Settings | W | Configuración* | Configurações* | Einstellungen* | Paramètres* | Nastavení* | Ustawienia* | Nastavenia* | Параметри* | Параметры* | 设置* | הגדרות* |
| System Settings | M | Ajustes del Sistema*; Configuración del Sistema* | Ajustes do Sistema* | Systemeinstellungen* | Réglages Système* | Nastavení systému* | Ustawienia systemowe* | Systémové nastavenia* | Системні параметри* | Системные настройки* | 系统设置* | הגדרות המערכת* |
| Control Panel | W | Panel de control* | Painel de Controle* | Systemsteuerung* | Panneau de configuration* | Ovládací panely* | Panel sterowania* | Ovládací panel* | Панель керування* | Панель управления* | 控制面板* | לוח הבקרה* |
| This PC | W | Este equipo* | Este Computador* | Dieser PC* | Ce PC* | Tento počítač* | Ten komputer* | Tento počítač* | Цей ПК* | Этот компьютер* | 此电脑* | מחשב זה* |
| Desktop | W | Escritorio* | Área de Trabalho* | Desktop* | Bureau* | Plocha* | Pulpit* | Pracovná plocha* | Робочий стіл* | рабочий стол* | 桌面* | שולחן העבודה* |
| Desktop | M | Escritorio* | Mesa* | Schreibtisch* | Bureau* | Plocha* | Biurko* | Plocha* | Робочий стіл* | Рабочий стол* | 桌面* | מכתבה* |
| Downloads | W | Descargas* | Downloads* | Downloads* | Téléchargements* | Stažené soubory* | Pobrane* | Stiahnuté súbory* | Завантаження* | Загрузки* | 下载* | הורדות* |
| Downloads | M | Descargas* | Transferências* | Downloads* | Téléchargements* | Stahování* | Pobrane rzeczy* | Stiahnuté* | Завантаження* | Загрузки* | 下载* | הורדות* |
| Documents | W | Documentos* | Documentos* | Dokumente* | Documents* | Dokumenty* | Dokumenty* | Dokumenty* | Документи* | Документы* | 文档* | מסמכים* |
| alias | M | alias* | alias* | Alias* | alias* | zástupce* | alias* | alias* | псевдонім* | псевдоним* | 替身* | קיצור* |
| Registry | W | Registro* | Registro* | Registrierung* | Registre* | registr* | rejestr* | databáza Registry* | реєстр* | реестр* | 注册表* | רישום* |
| Registry Editor | W | Editor del Registro* | Editor do Registro* | Registrierungs-Editor* | Éditeur du Registre* | Editor registru* | Edytor rejestru* | Editor databázy Registry* | Редактор реєстру* | Редактор реестра* | 注册表编辑器* | עורך הרישום* |
| taskbar | W | barra de tareas* | barra de tarefas* | Taskleiste* | barre des tâches* | hlavní panel* | pasek zadań* | panel úloh* | панель завдань* | панель задач* | 任务栏* | שורת המשימות* |
| Dock | M | Dock* | Dock* | Dock* | Dock* | Dock* | Dock* | Dock* | Dock* | Dock* | 程序坞* | Dock* |
| home folder | M | carpeta de inicio* | pasta pessoal* | Benutzerordner* | dossier de départ* | domovská složka* | folder domowy* | priečinok Domov* | Домівка* | личная папка* | 个人文件夹* | תיקיית הבית* |
| home folder | L | carpeta personal* | pasta pessoal* | Persönlicher Ordner* | dossier personnel* | domovská složka* | katalog domowy* | domovský priečinok | домашня тека* | домашняя папка* | 主文件夹* | תיקיית הבית |
| Applications | M | Aplicaciones* | Aplicativos* | Programme* | Applications* | Aplikace* | Aplikacje* | Aplikácie* | Програми* | Программы* | 应用程序* | יישומים |
