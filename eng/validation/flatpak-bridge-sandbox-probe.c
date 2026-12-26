#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <time.h>
#include <unistd.h>

/* A tiny static Flatpak client for the development host bridge, not FileCat. */
static const char *bridge = "/run/filecat/bridge-v1.sock";

static void fail(const char *step) {
    fprintf(stderr, "%s: %s\n", step, strerror(errno));
    exit(1);
}

static int receive_file(int connection, const char *label) {
    char tag = 0;
    char control[CMSG_SPACE(sizeof(int))] = {0};
    struct iovec payload = {.iov_base = &tag, .iov_len = 1};
    struct msghdr message = {.msg_iov = &payload, .msg_iovlen = 1,
                             .msg_control = control, .msg_controllen = sizeof(control)};
    ssize_t count = recvmsg(connection, &message, MSG_CMSG_CLOEXEC);
    if (count != 1 || tag != 'F' || message.msg_flags & (MSG_CTRUNC | MSG_TRUNC)) {
        fprintf(stderr, "%s: expected one file descriptor (count=%zd tag=%c)\n",
                label, count, tag ? tag : '?');
        exit(1);
    }
    struct cmsghdr *passed = CMSG_FIRSTHDR(&message);
    if (!passed || CMSG_NXTHDR(&message, passed) || passed->cmsg_level != SOL_SOCKET ||
        passed->cmsg_type != SCM_RIGHTS || passed->cmsg_len != CMSG_LEN(sizeof(int))) {
        fprintf(stderr, "%s: malformed descriptor transfer\n", label);
        exit(1);
    }
    int file;
    memcpy(&file, CMSG_DATA(passed), sizeof(file));
    struct stat facts;
    if (fstat(file, &facts) != 0 || !S_ISREG(facts.st_mode) || facts.st_nlink != 1 ||
        (fcntl(file, F_GETFL) & O_ACCMODE) != O_RDONLY) {
        fprintf(stderr, "%s: descriptor is not a read-only regular guard\n", label);
        exit(1);
    }
    printf("%s owner=%ld mode=%04o device=%lu inode=%lu\n", label,
           (long)facts.st_uid, facts.st_mode & 07777,
           (unsigned long)facts.st_dev, (unsigned long)facts.st_ino);
    fflush(stdout);
    return file;
}

static void expect(int connection, char wanted, const char *step) {
    char actual = 0;
    if (recv(connection, &actual, 1, 0) != 1 || actual != wanted) {
        fprintf(stderr, "%s: expected %c, got %c\n", step, wanted, actual ? actual : '?');
        exit(1);
    }
}

static void send_tag(int connection, char tag) {
    if (send(connection, &tag, 1, MSG_NOSIGNAL) != 1) fail("send protocol tag");
}

int main(int argc, char **argv) {
    int expect_denied = argc == 2 && strcmp(argv[1], "--expect-denied") == 0;
    int expect_machine_busy = argc == 2 && strcmp(argv[1], "--expect-machine-busy") == 0;
    int expect_account_busy = argc == 2 && strcmp(argv[1], "--expect-account-busy") == 0;
    int wait_account = argc == 2 && strcmp(argv[1], "--wait-account") == 0;
    int fork_worker = argc == 2 && strcmp(argv[1], "--fork-worker") == 0;
    int hold = argc == 2 && strcmp(argv[1], "--hold") == 0;
    if (argc != 1 && !expect_denied && !expect_machine_busy &&
        !expect_account_busy && !wait_account && !fork_worker && !hold) {
        fprintf(stderr, "use: sandbox-probe [--expect-denied|--expect-machine-busy|"
                        "--expect-account-busy|--wait-account|--fork-worker|--hold]\n");
        return 2;
    }
    if (hold && prctl(PR_SET_NAME, "FileCat", 0, 0, 0) != 0)
        fail("set synthetic FileCat process name");
    struct stat visible;
    int guard_visible = stat("/run/lock/filecat-launch-v1.active", &visible) == 0;
    int connection = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (connection < 0) fail("socket");
    struct sockaddr_un address = {.sun_family = AF_UNIX};
    snprintf(address.sun_path, sizeof(address.sun_path), "%s", bridge);
    if (connect(connection, (struct sockaddr *)&address, sizeof(address)) != 0) {
        if (expect_denied && (errno == ENOENT || errno == EACCES)) {
            printf("socket_grant=denied errno=%d\n", errno);
            return 0;
        }
        fail("connect bridge");
    }
    if (expect_denied) {
        fprintf(stderr, "a client without the socket grant connected\n");
        return 1;
    }
    if (guard_visible) {
        fprintf(stderr, "the machine guard pathname is visible inside the sandbox\n");
        return 1;
    }
    send_tag(connection, 'B');
    int active = receive_file(connection, "machine");
    if (flock(active, LOCK_SH | LOCK_NB) != 0) {
        if (expect_machine_busy && (errno == EWOULDBLOCK || errno == EAGAIN)) {
            puts("machine=busy");
            close(active);
            close(connection);
            return 0;
        }
        fail("take machine permit");
    }
    if (expect_machine_busy) {
        fprintf(stderr, "machine shared permit unexpectedly succeeded\n");
        return 1;
    }
    send_tag(connection, 'L');
    expect(connection, 'G', "machine admission release");
    int account = receive_file(connection, "account");
    if (wait_account) {
        puts("account=waiting");
        fflush(stdout);
    }
    int claim = flock(account, LOCK_EX | LOCK_NB);
    if (wait_account) {
        struct timespec delay = {.tv_sec = 0, .tv_nsec = 50000000};
        for (int attempt = 0; claim != 0 && attempt < 100 &&
                              (errno == EWOULDBLOCK || errno == EAGAIN); attempt++) {
            nanosleep(&delay, NULL);
            claim = flock(account, LOCK_EX | LOCK_NB);
        }
    }
    if (claim != 0) {
        if (expect_account_busy && (errno == EWOULDBLOCK || errno == EAGAIN)) {
            puts("account=busy");
            close(account);
            close(active);
            close(connection);
            return 0;
        }
        fail("take startup account claim");
    }
    if (expect_account_busy) {
        fprintf(stderr, "the second account claim unexpectedly succeeded\n");
        return 1;
    }
    send_tag(connection, 'A');
    expect(connection, 'S', "startup approval");
    printf("startup=approved uid=%ld pid=%ld flatpak_id=%s guard_visible=%d\n",
           (long)getuid(), (long)getpid(),
           getenv("FLATPAK_ID") ? getenv("FLATPAK_ID") : "missing", guard_visible);
    fflush(stdout);
    if (fork_worker) {
        pid_t worker = fork();
        if (worker < 0) fail("fork worker");
        if (worker == 0) {
            close(connection);
            /* Refresh the kernel's reported holder after fork. */
            if (flock(active, LOCK_SH | LOCK_NB) != 0 ||
                flock(account, LOCK_EX | LOCK_NB) != 0)
                fail("worker refresh locks");
            puts("worker=holding");
            fflush(stdout);
            sleep(5);
            puts("worker=retiring");
            fflush(stdout);
            close(account);
            close(active);
            return 0;
        }
        puts("owner=retired");
        fflush(stdout);
        close(account);
        close(active);
        close(connection);
        return 0;
    }
    if (hold) {
        char line[64];
        while (fgets(line, sizeof(line), stdin)) {
            if (strcmp(line, "release-account\n") == 0) {
                if (flock(account, LOCK_UN) != 0) fail("release account");
                puts("account=released");
            } else if (strcmp(line, "claim-account\n") == 0) {
                if (flock(account, LOCK_EX | LOCK_NB) != 0) fail("reclaim account");
                puts("account=claimed");
            } else if (strcmp(line, "exit\n") == 0) {
                break;
            } else {
                fprintf(stderr, "unexpected control command\n");
                return 1;
            }
            fflush(stdout);
        }
    }
    close(account);
    close(active);
    close(connection);
    return 0;
}
