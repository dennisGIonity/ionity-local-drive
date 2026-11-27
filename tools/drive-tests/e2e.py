import json, os, sys, urllib.request, urllib.parse, io, zipfile, hashlib, time, uuid
BASE = sys.argv[1]; MODE = sys.argv[2]
fails = []
def req(method, path, data=None, headers=None, raw=False):
    h = dict(headers or {})
    if isinstance(data, (dict, list)):
        data = json.dumps(data).encode(); h["Content-Type"] = "application/json"
    r = urllib.request.Request(BASE + path, data=data, method=method, headers=h)
    try:
        with urllib.request.urlopen(r, timeout=60) as resp:
            body = resp.read(); return resp.status, (body if raw else (json.loads(body) if body and resp.headers.get_content_type()=="application/json" else body)), resp.headers
    except urllib.error.HTTPError as e:
        return e.code, e.read(), e.headers
def check(name, cond, info=""):
    print(("PASS " if cond else "FAIL ") + name + ("" if cond else f"  -> {info!r}"[:300]))
    if not cond: fails.append(name)
def upload(dirp, name, data, extra=""):
    b = uuid.uuid4().hex
    body = (f"--{b}\r\nContent-Disposition: form-data; name=\"files\"; filename=\"{name}\"\r\nContent-Type: application/octet-stream\r\n\r\n").encode() + data + f"\r\n--{b}--\r\n".encode()
    return req("POST", f"/api/fs/upload?path={urllib.parse.quote(dirp)}{extra}", body, {"Content-Type": f"multipart/form-data; boundary={b}"})
q = urllib.parse.quote

s, j, _ = req("GET", "/api/fs/list?path=" + q("T"))
if s == 200: req("POST", "/api/fs/delete", {"paths": ["T"]})
s, _, _ = req("POST", "/api/fs/mkdir", {"path": "T/sub/deep"}); check("mkdir nested", s == 200)
s, j, _ = req("GET", "/api/fs/list?path=T"); check("list T", s == 200 and [e["name"] for e in j["entries"]] == ["sub"], j)
big = os.urandom(20 * 1024 * 1024 + 12345)
s, j, _ = upload("T", "big.bin", big); check("upload 20MB", s == 200 and j["saved"] == ["T/big.bin"], j)
s, data, _ = req("GET", "/api/fs/download?path=T/big.bin", raw=True); check("download 20MB intact", data == big, len(data))
s, data, h = req("GET", "/api/fs/download?path=T/big.bin", headers={"Range": "bytes=100-199"}, raw=True)
check("range 206", s == 206 and data == big[100:200] and h["Content-Range"] == f"bytes 100-199/{len(big)}", (s, len(data), h.get("Content-Range")))
s, data, h = req("GET", "/api/fs/download?path=T/big.bin", headers={"Range": "bytes=-10"}, raw=True)
check("suffix range", s == 206 and data == big[-10:], (s, len(data)))
s, j, _ = upload("T", "big.bin", b"x"); check("upload unique name", j["saved"] == ["T/big (1).bin"], j)
s, j, _ = upload("T", "empty.txt", b""); check("upload empty", s == 200, j)
s, data, _ = req("GET", "/api/fs/download?path=T/empty.txt", raw=True); check("empty roundtrip", s == 200 and data == b"", (s, data))
s, j, _ = upload("T", "a/b/c.txt", b"nested via folder upload"); check("folder upload path", j["saved"] == ["T/a/b/c.txt"], j)
mt = 1700000000000
s, j, _ = upload("T", "m.txt", b"mtime", f"&mtime={mt}&overwrite=true")
s, j, _ = req("GET", "/api/fs/list?path=T"); m = [e for e in j["entries"] if e["name"] == "m.txt"][0]
check("mtime preserved", m["modified"].startswith("2023-11-14T22:13:20"), m["modified"])
s, j, _ = upload("T", "m.txt", b"overwritten!", "&overwrite=true")
s, data, _ = req("GET", "/api/fs/text?path=T/m.txt", raw=True); check("overwrite", data == b"overwritten!", data)
s, _, _ = req("POST", "/api/fs/write-text", {"path": "T/note.md", "content": "# Note\nThe password: hunter2secret is here."}); check("write-text", s == 200)
s, data, _ = req("GET", "/api/fs/text?path=T/note.md", raw=True); check("read text", data.startswith(b"# Note"), data)
s, _, _ = req("POST", "/api/fs/rename", {"path": "T/note.md", "newName": "note2.md"}); check("rename", s == 200)
s, j, _ = req("POST", "/api/fs/rename", {"path": "T/m.txt", "newName": "note2.md"}); check("rename clash rejected", s == 400, (s, j))
s, j, _ = req("POST", "/api/fs/copy", {"paths": ["T/a"], "dest": "T/sub"}); check("copy folder", s == 200 and j["results"] == ["T/sub/a"], j)
s, data, _ = req("GET", "/api/fs/text?path=T/sub/a/b/c.txt", raw=True); check("copied content", data == b"nested via folder upload", data)
s, j, _ = req("POST", "/api/fs/copy", {"paths": ["T/a"], "dest": "T/a/b"}); check("copy into itself rejected", s == 400, (s, j))
s, j, _ = req("POST", "/api/fs/move", {"paths": ["T/note2.md"], "dest": "T/sub/deep"}); check("move", j["results"] == ["T/sub/deep/note2.md"], j)
s, j, _ = req("GET", "/api/fs/list?path=T/sub/deep"); check("moved present", [e["name"] for e in j["entries"]] == ["note2.md"], j)
s, j, _ = req("POST", "/api/fs/delete", {"paths": ["T/big (1).bin"]}); check("delete", s == 200)
s, j, _ = req("GET", "/api/fs/list?path=T"); check("deleted gone", "big (1).bin" not in [e["name"] for e in j["entries"]], j)
s, j, _ = req("POST", "/api/fs/delete", {"paths": [""]}); check("delete root refused", s == 400, (s, j))
s, j, _ = req("GET", "/api/fs/list?path=" + q("../etc")); check("traversal refused", s == 400, (s, j))
s, data, _ = req("GET", "/api/fs/zip?path=T/a", raw=True)
z = zipfile.ZipFile(io.BytesIO(data)); check("zip", "a/b/c.txt" in z.namelist() and z.read("a/b/c.txt") == b"nested via folder upload", z.namelist())
s, j, _ = req("GET", "/api/fs/search?q=c.txt&path=T"); check("search name", any(h["path"] == "T/a/b/c.txt" for h in j["hits"]), j)
s, j, _ = req("GET", "/api/fs/search?q=hunter2&path=T"); check("search content", any(h["path"] == "T/sub/deep/note2.md" for h in j["hits"]), j)
s, j, _ = req("GET", "/api/sync/manifest?path=T"); check("manifest", any(f["path"] == "T/big.bin" and f["size"] == len(big) for f in j["files"]), j)
s, j, _ = req("GET", "/api/ai/duplicates?path=T"); check("duplicates", any(set(g["paths"]) >= {"T/a/b/c.txt", "T/sub/a/b/c.txt"} for g in j["groups"]), j)
s, j, _ = req("GET", "/api/ai/insights"); check("insights", s == 200 and j["totalFiles"] > 0, j)
s, j, _ = req("GET", "/api/ai/scan-secrets?path=T"); check("scan secrets", any(f["path"] == "T/sub/deep/note2.md" for f in j["findings"]), j)
s, j, _ = req("GET", "/api/ai/tags?path=T"); check("tags", s == 200 and len(j["tags"]) > 0, j)
s, j, _ = req("GET", "/api/ai/summarize?path=T/sub/deep/note2.md"); check("summarize", s == 200, (s, j))
s, j, _ = req("GET", "/api/ai/organize/plan?path=T"); check("organize plan", any(p["to"] == "T/Text/m.txt" for p in j["plan"]), j)
s, j, _ = req("POST", "/api/ai/organize/apply", {"path": "T/sub/a/b"}); check("organize apply", s == 200 and j["moved"] == 1, j)
s, j, _ = req("GET", "/api/fs/list?path=T/sub/a/b/Text"); check("organized", [e["name"] for e in j["entries"]] == ["c.txt"], j)
s, j, _ = req("POST", "/api/paste/text", {"text": "hi", "device": "t"}); check("paste text", s == 200)
b = uuid.uuid4().hex
s, j, _ = req("POST", "/api/paste/file", (f"--{b}\r\nContent-Disposition: form-data; name=\"files\"; filename=\"p.txt\"\r\n\r\n").encode() + b"pasted" + f"\r\n--{b}--\r\n".encode(), {"Content-Type": f"multipart/form-data; boundary={b}"})
check("paste file", s == 200 and j["items"][0]["size"] == 6, j)
pid = j["items"][0]["id"]; ppath = j["items"][0]["filePath"]
s, _, _ = req("DELETE", "/api/paste/" + pid); s2, _, _ = req("GET", "/api/fs/download?path=" + q(ppath), raw=True)
check("paste remove deletes file", s == 200 and s2 == 404, (s, s2))
s, j, _ = req("GET", "/api/system/info"); check("system info", s == 200 and j["storageMode"] == MODE and j["files"] > 0, j)
# WebDAV
s, data, _ = req("PROPFIND", "/dav/T", headers={"Depth": "1"}, raw=True); check("dav propfind", s == 207 and b"/dav/T/big.bin" in data, (s, data[:200]))
s, _, _ = req("PUT", "/dav/T/dav.txt", b"dav body"); check("dav put", s == 201, s)
s, data, _ = req("GET", "/dav/T/dav.txt", raw=True); check("dav get", data == b"dav body", data)
s, _, _ = req("MKCOL", "/dav/T/davdir"); check("dav mkcol", s == 201, s)
s, _, _ = req("MOVE", "/dav/T/dav.txt", headers={"Destination": BASE + "/dav/T/davdir/renamed.txt"}); check("dav move+rename", s == 201, s)
s, data, _ = req("GET", "/dav/T/davdir/renamed.txt", raw=True); check("dav moved", data == b"dav body", (s, data))
s, _, _ = req("DELETE", "/dav/T/davdir"); check("dav delete", s == 204, s)
if MODE == "GoogleDrive":
    s, j, _ = req("GET", "/api/fs/list?path=Docs"); names = [e["name"] for e in j["entries"]]
    check("google doc exported name, form hidden", "Plan.docx" in names and "form" not in names and "readme.txt" in names, names)
    s, data, _ = req("GET", "/api/fs/download?path=Docs/Plan.docx", raw=True); check("google doc export", data.startswith(b"PK-exported-Plan"), data)
    s, data, _ = req("GET", "/api/fs/download?path=" + q("clip shortcut"), raw=True); check("shortcut followed", data == bytes(range(256)) * 40, len(data))
    s, j, _ = req("GET", "/api/fs/search?q=cloud"); check("drive fulltext", any(h["path"] == "Docs/readme.txt" for h in j["hits"]), j)
s, _, _ = req("POST", "/api/fs/delete", {"paths": ["T"]})
print("\n%d failures" % len(fails), fails)
