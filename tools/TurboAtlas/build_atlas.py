#!/usr/bin/env python3
"""Build or query the Turbo Atlas SQLite database for the verified game build."""
import hashlib, json, os, sqlite3, subprocess, sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
with open(os.path.join(ROOT, "docs", "u60-patch-manifest.json")) as manifest:
    PIN = json.load(manifest)
BUILD = PIN["oni_build"].split("-")
DB_PATH = os.path.join(ROOT, "atlas", f"oni-{BUILD[0].lower()}-{BUILD[1]}.db")
ONI_MANAGED = os.environ.get(
    "ONI_MANAGED_DIR",
    os.path.expanduser("~/.local/share/Steam/steamapps/common/OxygenNotIncluded/OxygenNotIncluded_Data/Managed"),
)


def build():
    with open(os.path.join(ONI_MANAGED, "Assembly-CSharp.dll"), "rb") as source:
        if hashlib.sha256(source.read()).hexdigest() != PIN["source_sha256"]:
            sys.exit("Game assembly differs from the patch manifest. Verify the new build before indexing.")
    os.makedirs(os.path.dirname(DB_PATH), exist_ok=True)
    if os.path.exists(DB_PATH):
        os.remove(DB_PATH)

    subprocess.run(
        ["mise", "exec", "--", "dotnet", "build", os.path.join(ROOT, "tools/TurboAtlas/TurboAtlas.csproj"), "-c", "Release"],
        cwd=ROOT,
        check=True,
    )
    exe = os.path.join(ROOT, "tools/TurboAtlas/bin/Release/net10.0/TurboAtlas")

    conn = sqlite3.connect(DB_PATH)
    cur = conn.cursor()
    cur.executescript(
        """
        PRAGMA journal_mode = OFF;
        PRAGMA synchronous = OFF;
        CREATE TABLE types (
            full_name TEXT PRIMARY KEY,
            asm TEXT, ns TEXT, name TEXT, base_type TEXT, interfaces TEXT,
            is_public INTEGER, field_count INTEGER, method_count INTEGER
        );
        CREATE TABLE methods (
            full_name TEXT PRIMARY KEY,
            asm TEXT, type_name TEXT, name TEXT,
            il_hash TEXT, il_bytes INTEGER, ins_count INTEGER,
            is_public INTEGER, is_static INTEGER,
            is_pinvoke INTEGER, pinvoke_module TEXT, pinvoke_entry TEXT
        );
        CREATE TABLE calls (
            caller TEXT, callee TEXT, callee_type TEXT, callee_name TEXT
        );
        CREATE TABLE field_access (
            method TEXT, field_type TEXT, field_name TEXT, is_write INTEGER
        );
        CREATE TABLE allocs (
            method TEXT, alloc_type TEXT, is_array INTEGER, count INTEGER
        );
        CREATE VIRTUAL TABLE methods_fts USING fts5(full_name, type_name, name, content='methods', content_rowid='rowid');
        """
    )

    for dll in ["Assembly-CSharp.dll", "Assembly-CSharp-firstpass.dll"]:
        src = os.path.join(ONI_MANAGED, dll)
        ndjson = os.path.join(ROOT, "atlas", f"{dll}.ndjson")
        subprocess.run([exe, src, ndjson], check=True)

        types_batch, methods_batch, calls_batch, fields_batch, allocs_batch = [], [], [], [], []
        with open(ndjson, "r", encoding="utf-8-sig") as f:
            for line in f:
                rec = json.loads(line)
                k = rec["kind"]
                if k == "type":
                    types_batch.append((rec["full_name"], rec["asm"], rec["ns"], rec["name"], rec["base_type"], rec["interfaces"], int(rec["is_public"]), rec["field_count"], rec["method_count"]))
                elif k == "method":
                    methods_batch.append((rec["full_name"], rec["asm"], rec["type_name"], rec["name"], rec["il_hash"], rec["il_bytes"], rec["ins_count"], int(rec["is_public"]), int(rec["is_static"]), int(rec["is_pinvoke"]), rec["pinvoke_module"], rec["pinvoke_entry"]))
                elif k == "call":
                    calls_batch.append((rec["caller"], rec["callee"], rec["callee_type"], rec["callee_name"]))
                elif k == "field_access":
                    fields_batch.append((rec["method"], rec["field_type"], rec["field_name"], int(rec["is_write"])))
                elif k == "alloc":
                    allocs_batch.append((rec["method"], rec["alloc_type"], int(rec["is_array"]), rec["count"]))
        cur.executemany("INSERT OR REPLACE INTO types VALUES (?,?,?,?,?,?,?,?,?)", types_batch)
        cur.executemany("INSERT OR REPLACE INTO methods VALUES (?,?,?,?,?,?,?,?,?,?,?,?)", methods_batch)
        cur.executemany("INSERT INTO calls VALUES (?,?,?,?)", calls_batch)
        cur.executemany("INSERT INTO field_access VALUES (?,?,?,?)", fields_batch)
        cur.executemany("INSERT INTO allocs VALUES (?,?,?,?)", allocs_batch)
        conn.commit()
        os.remove(ndjson)

    cur.executescript(
        """
        CREATE INDEX idx_methods_type ON methods(type_name);
        CREATE INDEX idx_methods_pinvoke ON methods(is_pinvoke) WHERE is_pinvoke = 1;
        CREATE INDEX idx_calls_caller ON calls(caller);
        CREATE INDEX idx_calls_callee ON calls(callee);
        CREATE INDEX idx_calls_callee_type ON calls(callee_type, callee_name);
        CREATE INDEX idx_field_target ON field_access(field_type, field_name, is_write);
        CREATE INDEX idx_field_method ON field_access(method);
        CREATE INDEX idx_allocs_method ON allocs(method);
        CREATE INDEX idx_allocs_type ON allocs(alloc_type);
        INSERT INTO methods_fts(methods_fts) VALUES('rebuild');
        """
    )
    conn.commit()
    t = cur.execute("SELECT COUNT(*) FROM types").fetchone()[0]
    m = cur.execute("SELECT COUNT(*) FROM methods").fetchone()[0]
    c = cur.execute("SELECT COUNT(*) FROM calls").fetchone()[0]
    fa = cur.execute("SELECT COUNT(*) FROM field_access").fetchone()[0]
    al = cur.execute("SELECT COUNT(*) FROM allocs").fetchone()[0]
    p = cur.execute("SELECT COUNT(*) FROM methods WHERE is_pinvoke = 1").fetchone()[0]
    conn.close()
    mb = os.path.getsize(DB_PATH) / (1024 * 1024)
    print(f"Built {DB_PATH} ({mb:.1f} MB): {t} types, {m} methods, {c} calls, {fa} field accesses, {al} alloc sites, {p} P/Invokes")


def query(cmd, arg):
    conn = sqlite3.connect(DB_PATH)
    cur = conn.cursor()
    if cmd == "search":
        rows = cur.execute(
            "SELECT m.full_name, m.il_hash, m.il_bytes FROM methods m JOIN methods_fts f ON m.rowid = f.rowid WHERE methods_fts MATCH ? LIMIT 30",
            (arg,),
        ).fetchall()
        for fn, h, b in rows:
            print(f"{h}  {b:5d}B  {fn}")
    elif cmd == "callers":
        rows = cur.execute(
            "SELECT caller FROM calls WHERE callee LIKE ? LIMIT 40",
            (f"%{arg}%",),
        ).fetchall()
        for (c,) in rows:
            print(c)
    elif cmd == "callees":
        rows = cur.execute(
            "SELECT callee FROM calls WHERE caller LIKE ? LIMIT 40",
            (f"%{arg}%",),
        ).fetchall()
        for (c,) in rows:
            print(c)
    elif cmd == "pinvokes":
        rows = cur.execute(
            "SELECT pinvoke_module, pinvoke_entry, full_name FROM methods WHERE is_pinvoke = 1 AND pinvoke_module LIKE ? ORDER BY pinvoke_module, pinvoke_entry",
            (f"%{arg}%",),
        ).fetchall()
        for mod, entry, fn in rows:
            print(f"{mod}::{entry}  <-  {fn}")
    elif cmd in ("field-writers", "field-readers"):
        is_w = 1 if cmd == "field-writers" else 0
        rows = cur.execute(
            "SELECT method, field_type, field_name FROM field_access WHERE is_write = ? AND (field_type || '.' || field_name) LIKE ? LIMIT 50",
            (is_w, f"%{arg}%"),
        ).fetchall()
        for m, ft, fn in rows:
            print(f"{m}  ({'W' if is_w else 'R'} {ft}.{fn})")
    elif cmd == "allocs":
        rows = cur.execute(
            "SELECT method, alloc_type, count FROM allocs WHERE method LIKE ? ORDER BY count DESC LIMIT 50",
            (f"%{arg}%",),
        ).fetchall()
        for m, at, cnt in rows:
            print(f"{cnt:3d}x  {at}  in  {m}")
    else:
        print("usage: build_atlas.py build | search <fts> | callers <substr> | callees <substr> | pinvokes <module> | field-writers <Type.Field> | field-readers <Type.Field> | allocs <method-substr>")
    conn.close()


if __name__ == "__main__":
    if len(sys.argv) >= 2 and sys.argv[1] == "build":
        build()
    elif len(sys.argv) >= 3:
        query(sys.argv[1], sys.argv[2])
    else:
        print("usage: build_atlas.py build | search <fts> | callers <substr> | callees <substr> | pinvokes <module>")
