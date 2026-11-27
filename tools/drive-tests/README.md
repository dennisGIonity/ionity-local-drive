# Drive backend tests

`fake_drive.py` is a small Google Drive v3 emulator; `e2e.py` drives the full HTTP API
(files, ranges, 20 MB resumable upload, rename/copy/move/delete, zip, search, sync manifest,
AI tools, PasteZone, WebDAV, Google Docs export, shortcuts).

```bash
python3 tools/drive-tests/fake_drive.py 18900 &
# in the build output folder, with ionity.config.json using HttpPort 18080 and a dummy
# ionity-data/google-drive-token.json ({"client_id":"x","refresh_token":"y"}):
IONITY_GOOGLE_API_BASE=http://127.0.0.1:18900 \
IONITY_GOOGLE_TOKEN_URL=http://127.0.0.1:18900/token dotnet IonityLocalDrive.dll
python3 tools/drive-tests/e2e.py http://127.0.0.1:18080 GoogleDrive
# Local mode: set "StorageMode": "Local" and run  e2e.py http://127.0.0.1:18080 Local
```
