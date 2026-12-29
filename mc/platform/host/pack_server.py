"""Serve only the public ZIP to the local client. The control directory is private."""
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread

DEFAULT_PORT = 32903


def pack_url(port):
    return f"http://127.0.0.1:{port}/caotaicup.zip"


PACK_URL = pack_url(DEFAULT_PORT)


@contextmanager
def serve_pack(archive, port=DEFAULT_PORT):
    content = archive.read_bytes()

    class ResourceHandler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path != "/caotaicup.zip":
                self.send_error(404)
                return
            self.send_response(200)
            self.send_header("Content-Type", "application/zip")
            self.send_header("Content-Length", str(len(content)))
            self.end_headers()
            self.wfile.write(content)

    with ThreadingHTTPServer(("127.0.0.1", port), ResourceHandler) as http:
        worker = Thread(target=http.serve_forever, daemon=True)
        worker.start()
        try:
            yield
        finally:
            http.shutdown()
            worker.join()
