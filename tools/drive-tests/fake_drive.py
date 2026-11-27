"""Minimal Google Drive v3 emulator for testing Ionity Local Drive's GoogleDriveBackend."""
import json, re, sys, uuid, hashlib, threading
from http.server import ThreadingHTTPServer, BaseHTTPRequestHandler
from urllib.parse import urlparse, parse_qs
from datetime import datetime, timezone

ROOT = "1FPglU6NBZIm-KKR-Nal_mx5owEMXV-1C"
FOLDER = "application/vnd.google-apps.folder"
lock = threading.Lock()
files = {}      # id -> dict
content = {}    # id -> bytes
sessions = {}   # sid -> {meta, fileId, data}
changes = []    # list of (n, fileId, parents)
counter = [0]

def now(): return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%f")[:-3] + "Z"

def add(name, mime, parents, data=None, fid=None, **extra):
    fid = fid or uuid.uuid4().hex[:20]
    files[fid] = dict(id=fid, name=name, mimeType=mime, parents=parents, trashed=False, modifiedTime=now(), **extra)
    if data is not None:
        content[fid] = data
    touch(fid)
    return fid

def touch(fid):
    counter[0] += 1
    changes.append((counter[0], fid, list(files[fid].get("parents", []))))

def view(f):
    d = {k: v for k, v in f.items() if k != "trashed"}
    if f["id"] in content:
        d["size"] = str(len(content[f["id"]]))
        d["md5Checksum"] = hashlib.md5(content[f["id"]]).hexdigest()
    return d

add("Offline_Server", FOLDER, [], fid=ROOT)
docs = add("Docs", FOLDER, [ROOT])
add("readme.txt", "text/plain", [docs], b"hello from the cloud secret=abcdefgh123\n")
add("Plan", "application/vnd.google-apps.document", [docs])
add("form", "application/vnd.google-apps.form", [docs])
vid = add("clip.bin", "application/octet-stream", [ROOT], bytes(range(256)) * 40)
add("clip shortcut", "application/vnd.google-apps.shortcut", [ROOT],
    shortcutDetails={"targetId": vid, "targetMimeType": "application/octet-stream"})

class H(BaseHTTPRequestHandler):
    def log_message(self, *a): pass

    def send(self, code, body=b"", ctype="application/json", headers=None):
        if isinstance(body, (dict, list)): body = json.dumps(body).encode()
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        for k, v in (headers or {}).items(): self.send_header(k, v)
        self.end_headers()
        self.wfile.write(body)

    def body(self):
        n = int(self.headers.get("Content-Length") or 0)
        return self.rfile.read(n) if n else b""

    def auth_ok(self):
        if self.path.startswith("/token"): return True
        if self.headers.get("Authorization") != "Bearer test-token":
            self.send(401, {"error": {"message": "bad token"}}); return False
        return True

    def route(self, method):
        if not self.auth_ok(): return
        u = urlparse(self.path); q = {k: v[0] for k, v in parse_qs(u.query).items()}; p = u.path
        with lock:
            if p == "/token":
                self.body(); return self.send(200, {"access_token": "test-token", "expires_in": 3600, "refresh_token": "rt-from-login"})
            if p == "/drive/v3/about":
                return self.send(200, {"storageQuota": {"limit": "16106127360", "usage": "1000"}})
            if p == "/drive/v3/changes/startPageToken":
                return self.send(200, {"startPageToken": str(counter[0] + 1)})
            if p == "/drive/v3/changes":
                start = int(q["pageToken"])
                ch = [{"fileId": f, "removed": False, "file": {"parents": par}} for n, f, par in changes if n >= start]
                return self.send(200, {"changes": ch, "newStartPageToken": str(counter[0] + 1)})
            if p == "/drive/v3/files" and method == "GET":
                qq = q.get("q", "")
                m = re.match(r"'([^']+)' in parents and trashed = false", qq)
                if m:
                    res = [view(f) for f in files.values() if m.group(1) in f["parents"] and not f["trashed"]]
                else:
                    m = re.match(r"fullText contains '(.*)' and trashed = false", qq)
                    term = m.group(1).replace("\\'", "'").lower().encode()
                    res = [{"id": i} for i, d in content.items() if term in d.lower() and not files[i]["trashed"]]
                return self.send(200, {"files": res})
            if p == "/drive/v3/files" and method == "POST":
                meta = json.loads(self.body())
                fid = add(meta["name"], meta.get("mimeType", "application/octet-stream"), meta.get("parents", []))
                return self.send(200, view(files[fid]))
            m = re.match(r"^/drive/v3/files/([^/]+)(/export|/copy)?$", p)
            if m:
                fid, sub = m.group(1), m.group(2)
                if fid not in files or files[fid]["trashed"] and method == "GET":
                    return self.send(404, {"error": {"message": "File not found: " + fid}})
                f = files[fid]
                if sub == "/export":
                    return self.send(200, b"PK-exported-" + f["name"].encode(), q["mimeType"])
                if sub == "/copy":
                    meta = json.loads(self.body())
                    nid = add(meta.get("name", f["name"]), f["mimeType"], meta.get("parents", f["parents"]), content.get(fid))
                    return self.send(200, {"id": nid})
                if method == "GET":
                    if q.get("alt") == "media":
                        data = content.get(fid, b"")
                        rng = self.headers.get("Range")
                        if rng:
                            a, b = re.match(r"bytes=(\d+)-(\d*)", rng).groups()
                            a = int(a); b = int(b) if b else len(data) - 1
                            return self.send(206, data[a:b + 1], "application/octet-stream",
                                             {"Content-Range": f"bytes {a}-{b}/{len(data)}"})
                        return self.send(200, data, "application/octet-stream")
                    return self.send(200, {**view(f), "capabilities": {"canAddChildren": True}})
                if method == "PATCH":
                    meta = json.loads(self.body() or b"{}")
                    if "name" in meta: f["name"] = meta["name"]
                    if meta.get("trashed"): f["trashed"] = True
                    if "addParents" in q:
                        f["parents"] = [x for x in f["parents"] if x != q["removeParents"]] + [q["addParents"]]
                    f["modifiedTime"] = now(); touch(fid)
                    return self.send(200, {"id": fid})
            m = re.match(r"^/upload/drive/v3/files(?:/([^/]+))?$", p)
            if m:
                meta = json.loads(self.body() or b"{}")
                sid = uuid.uuid4().hex
                sessions[sid] = {"meta": meta, "fileId": m.group(1), "data": bytearray()}
                return self.send(200, b"", headers={"Location": f"http://127.0.0.1:{PORT}/upload/session/{sid}"})
            m = re.match(r"^/upload/session/(\w+)$", p)
            if m and method == "PUT":
                s = sessions[m.group(1)]
                chunk = self.body()
                cr = self.headers.get("Content-Range")
                mm = re.match(r"bytes (\d+)-(\d+)/(\d+|\*)", cr) or re.match(r"bytes \*/(\d+)", cr)
                if mm and mm.lastindex == 3:
                    assert int(mm.group(1)) == len(s["data"]), (cr, len(s["data"]))
                s["data"] += chunk
                total = mm.group(mm.lastindex)
                if total == "*":
                    return self.send(308, b"", headers={"Range": f"bytes=0-{len(s['data'])-1}"})
                meta = s["meta"]
                if s["fileId"]:
                    fid = s["fileId"]; content[fid] = bytes(s["data"])
                    if "name" in meta: files[fid]["name"] = meta["name"]
                    files[fid]["modifiedTime"] = meta.get("modifiedTime", now()); touch(fid)
                else:
                    fid = add(meta["name"], "application/octet-stream", meta["parents"], bytes(s["data"]))
                    if "modifiedTime" in meta: files[fid]["modifiedTime"] = meta["modifiedTime"]
                return self.send(200, view(files[fid]))
        self.send(404, {"error": {"message": "no route " + method + " " + p}})

    def do_GET(self): self.route("GET")
    def do_POST(self): self.route("POST")
    def do_PATCH(self): self.route("PATCH")
    def do_PUT(self): self.route("PUT")

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 18900
ThreadingHTTPServer(("127.0.0.1", PORT), H).serve_forever()
