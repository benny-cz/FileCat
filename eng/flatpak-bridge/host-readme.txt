filecat-flatpak-bridge: launch locks for FileCat's Flatpak
==========================================================

FileCat starts only while it holds two locks: one for the computer, so that no scan of a disk runs beside a
FileCat, and one for your account, so that two FileCats never change the same files at once. A Flatpak cannot
reach them from inside its sandbox. This small service hands them out from outside. Without it, FileCat's
Flatpak does not start.

What it does
------------
systemd listens on /run/filecat/bridge-v1.sock and starts the service with the first FileCat. The service runs
as root, because it looks through the processes of every account for older FileCats that do not use the locks.
It gives a program nothing but read-only access to the lock files of the computer and of the program's own
account. systemd limits what the service itself can reach; see
    systemctl cat filecat-account-bridge.service

A FileCat that runs keeps its locks when this service stops, is updated or is removed.

If FileCat's Flatpak refuses to start
-------------------------------------
The window says why. The details are in the journal:
    journalctl -u filecat-account-bridge.service
The socket has to be on:
    sudo systemctl enable --now filecat-account-bridge.socket

"The lock file filecat-launch-v1... has unsafe ownership or binding": another account has taken the name of
this file in /run/lock. Restart the computer; the service makes the files before anyone signs in. If the line
names .filecat-mutation-owner-v1.lock, that is your account's own: while no FileCat runs, delete the folder
filecat-mutation-v1 in /run/user/UID, UID being the number that "id -u" prints.

A line about /proc that ends in "(hidepid)": this system hides the processes of other accounts from the
service. If "findmnt /proc" shows the option hidepid and a group (gid=), let the service into that group:
    sudo systemctl edit filecat-account-bridge.service
and add these two lines, with the number of the group:
    [Service]
    SupplementaryGroups=NUMBER
With hidepid=ptraceable the service cannot see the other processes at all, and FileCat's Flatpak does not start.

Turning it off
--------------
    sudo systemctl disable --now filecat-account-bridge.socket
An update of the package leaves it off. Remove the package when no account uses FileCat's Flatpak any more.

FileCat's packages from a system repository, its AppImage and its tarball do not need this service.
More: https://www.filecat.eu/download/
