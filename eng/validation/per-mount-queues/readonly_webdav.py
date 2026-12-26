#!/usr/bin/env python3
"""A read-only WebDAV (class 1) server for one folder, for the macOS stalled-mount check.

eng/validation/per-mount-queues/stalled-mount-macos.sh mounts it with mount_webdav (no administrator rights needed) and
stops it with SIGSTOP: every request on the mount then waits, as on a server that stopped answering. It answers OPTIONS,
PROPFIND (depth 0 and 1), GET and HEAD; anything else is refused, so the mount is read-only. Only for 127.0.0.1.

Usage: readonly_webdav.py FOLDER PORT_FILE
Serves FOLDER on a free port of 127.0.0.1 and writes the port to PORT_FILE once it listens.
"""

import email.utils
import html
import os
import socketserver
import sys
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


class LoopbackServer(ThreadingHTTPServer):
    daemon_threads = True

    def server_bind(self):
        # HTTPServer.server_bind looks the address up in DNS (socket.getfqdn), which waited 35 s on the test Mac.
        socketserver.TCPServer.server_bind(self)
        self.server_name, self.server_port = "127.0.0.1", self.server_address[1]


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    root = ""

    def log_message(self, format, *args):
        sys.stderr.write("webdav: " + (format % args) + "\n")

    def local_path(self):
        path = urllib.parse.unquote(urllib.parse.urlsplit(self.path).path)
        parts = [part for part in path.split("/") if part not in ("", ".")]
        if ".." in parts:
            return None
        return os.path.join(self.root, *parts)

    def send(self, status, body=b"", content_type="text/plain; charset=utf-8", headers=()):
        self.send_response(status)
        for name, value in headers:
            self.send_header(name, value)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        if self.command != "HEAD" and body:
            self.wfile.write(body)

    def drain(self):
        length = int(self.headers.get("Content-Length") or 0)
        if length > 0:
            self.rfile.read(length)

    def do_OPTIONS(self):
        self.drain()
        self.send(200, headers=[("DAV", "1"), ("Allow", "OPTIONS, GET, HEAD, PROPFIND"), ("MS-Author-Via", "DAV")])

    def do_GET(self):
        self.drain()
        path = self.local_path()
        if path is None or not os.path.isfile(path):
            self.send(404, b"not found")
            return
        with open(path, "rb") as file:
            body = file.read()
        self.send(200, body, "application/octet-stream",
                  [("Last-Modified", email.utils.formatdate(os.path.getmtime(path), usegmt=True))])

    do_HEAD = do_GET

    def do_PROPFIND(self):
        self.drain()
        path = self.local_path()
        if path is None or not os.path.exists(path):
            self.send(404, b"not found")
            return
        href = urllib.parse.urlsplit(self.path).path or "/"
        entries = [(href, path)]
        if os.path.isdir(path) and self.headers.get("Depth", "infinity") != "0":
            base = href if href.endswith("/") else href + "/"
            for name in sorted(os.listdir(path)):
                entries.append((base + urllib.parse.quote(name), os.path.join(path, name)))
        responses = "".join(self.response(entry_href, entry_path) for entry_href, entry_path in entries)
        body = ('<?xml version="1.0" encoding="utf-8"?>\n<D:multistatus xmlns:D="DAV:">' + responses +
                "</D:multistatus>").encode("utf-8")
        self.send(207, body, 'application/xml; charset="utf-8"')

    @staticmethod
    def response(href, path):
        info = os.stat(path)
        folder = os.path.isdir(path)
        if folder and not href.endswith("/"):
            href += "/"
        modified = email.utils.formatdate(info.st_mtime, usegmt=True)
        props = ("<D:resourcetype>" + ("<D:collection/>" if folder else "") + "</D:resourcetype>" +
                 ("" if folder else "<D:getcontentlength>%d</D:getcontentlength>" % info.st_size) +
                 "<D:getlastmodified>%s</D:getlastmodified>" % modified +
                 '<D:getetag>"%x-%x"</D:getetag>' % (info.st_ino, int(info.st_mtime * 1000)) +
                 ("" if folder else "<D:getcontenttype>application/octet-stream</D:getcontenttype>"))
        return ("<D:response><D:href>%s</D:href><D:propstat><D:prop>%s</D:prop>"
                "<D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>") % (html.escape(href), props)

    def refuse(self):
        self.drain()
        self.send(405, b"read-only", headers=[("Allow", "OPTIONS, GET, HEAD, PROPFIND")])

    do_PUT = do_DELETE = do_MKCOL = do_COPY = do_MOVE = do_LOCK = do_UNLOCK = do_PROPPATCH = do_POST = refuse


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    Handler.root = os.path.realpath(sys.argv[1])
    server = LoopbackServer(("127.0.0.1", 0), Handler)
    with open(sys.argv[2] + ".tmp", "w") as port_file:
        port_file.write(str(server.server_address[1]))
    os.replace(sys.argv[2] + ".tmp", sys.argv[2])
    server.serve_forever()


if __name__ == "__main__":
    main()
