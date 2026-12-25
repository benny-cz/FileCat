# What a terminal shows, cell by cell

A terminal may put right-to-left letters in order by itself. filecat-tui puts them in order too, so it asks the terminal to leave the cells as they are (`CSI 8 l`). Whether a terminal obeys can only be seen on its screen. This check photographs GNOME Terminal with filecat-tui in it and compares the character in each cell with the one that filecat-tui wrote there. It is the VTE row of gate G-EX5-TERMINALS (`docs/design/localization/TESTS.md` §12). No knowledge of Hebrew is needed.

## Run it

On a Linux machine that is only for tests, as an ordinary user. It opens windows on a display of its own (`Xvfb`) in a D-Bus session of its own.

1. Install `gnome-terminal xvfb xdotool imagemagick dbus python3-pil python3-numpy python3-pyte fonts-dejavu fonts-noto-cjk`.
2. Publish filecat-tui with the test languages, and copy the result into the folder `tui` beside these scripts:
   `dotnet publish src/FileCat.Terminal.PrivateHost -c Release -r linux-x64 --self-contained true -p:FileCatTestLanguages=true -o <folder>`
3. `bash run.sh <new folder>`. It takes about two minutes and ends with `cells: <n> wrong: <m>`.

## Read the result

One line for each picture says how many cells show another character than the written one, with the first six places: row, column, the written character, the one that is there, and how far each is from what the picture shows (0 = the same).

- `mirrored` (Hebrew letters), `wide` (Chinese ones) and `english`: 0 cells. All three list names in Hebrew, Cyrillic and Chinese.
- `control`: many cells. Here `relay.py` turns the request around, so that the terminal does put the letters in order. A control without a fault means that the check does not see anything.

Look at a few pictures yourself as well.

## How it works

`drive.py` opens the terminal, presses the keys and takes a picture after each step. `relay.py` stands between the terminal and filecat-tui and records what was written, with the time. `grid.py` replays the record into cells. `templates.py` photographs every character that occurs alone in a cell of the same terminal, with `pages.py`. `judge.py` compares.
