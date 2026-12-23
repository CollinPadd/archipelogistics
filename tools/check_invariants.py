#!/usr/bin/env python3
"""Run (or offline-validate) db/tests/invariants.sql.

Contract: every block returns ZERO rows when its invariant holds.

    python check_invariants.py --offline          # no server: parse each block
                                                  # with the real PG grammar and
                                                  # resolve every column against
                                                  # EVERY applied migration
    python check_invariants.py --dsn postgresql://user:pw@host/db

Offline mode is what runs when there is no database yet. It cannot tell you
an invariant holds; it can tell you the query that checks it is well-formed
and refers to columns that exist, which is the failure that otherwise shows
up the first time anyone tries to run the suite.

CHANGED 2026-12-23: the offline catalog is built from ALL of db/0NN_*.sql,
not from 001_schema.sql alone. 002 added ops.idempotency and 004 added the
prov and cost schemas, so an invariant over a table created by a later
migration was reported as a BAD REF against a schema that simply had not
been read. The migrations are forward-only and numbered, so reading them in
order reproduces the catalog the database actually has - which is the whole
claim offline mode makes.
"""
import argparse, glob, io, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, ".."))
# Every forward-only migration, in applied order. Sorted lexically, which for
# a zero-padded NNN_ prefix is numeric order.
MIGRATIONS = sorted(glob.glob(os.path.join(ROOT, "db", "[0-9][0-9][0-9]_*.sql")))
SCHEMA = os.path.join(ROOT, "db", "001_schema.sql")
TESTS = os.path.join(ROOT, "db", "tests", "invariants.sql")


def blocks(path):
    """[(id, scope, enforced, sql)] from the @id-tagged file."""
    txt = io.open(path, encoding="utf-8").read()
    out = []
    for m in re.finditer(r"-- @id:\s*(\S+)\s*\n(.*?)(?=\n-- @id:|\Z)", txt, re.S):
        bid, body = m.group(1), m.group(2)
        scope = re.search(r"-- @scope:\s*(\S+)", body)
        enf = re.search(r"-- @enforced:\s*(.+)", body)
        sql = "\n".join(l for l in body.splitlines() if not l.strip().startswith("--")).strip()
        out.append((bid, scope.group(1) if scope else "?",
                    enf.group(1).strip() if enf else "?", sql))
    return out


# ------------------------------------------------------------- offline

def schema_catalog():
    """'schema.relation' -> set(columns), for every table and view in db/.

    Built from all the migrations in order, because they are forward-only:
    reading 001 alone described the database as it was two migrations ago.
    """
    import pglast
    from pglast import ast
    cat = {}   # 'schema.rel' -> set(cols)   (tables AND views)
    for path in MIGRATIONS:
        tree = pglast.parse_sql(io.open(path, encoding="utf-8").read())
        for raw in tree:
            s = raw.stmt
            if isinstance(s, ast.CreateStmt):
                name = "%s.%s" % (s.relation.schemaname or "public", s.relation.relname)
                cat[name] = {e.colname for e in (s.tableElts or [])
                             if isinstance(e, ast.ColumnDef)}
            elif isinstance(s, ast.ViewStmt):
                name = "%s.%s" % (s.view.schemaname or "public", s.view.relname)
                cols = set()
                # CREATE RECURSIVE VIEW declares its output names in `aliases`
                # and is the only way prov.v_origin can be written at all - a
                # recursive view's own columns cannot be inferred from its
                # target list, because the self-reference needs them to
                # already be named. Prefer the declared list when present.
                for a in (getattr(s, "aliases", None) or []):
                    cols.add(a.sval if hasattr(a, "sval") else str(a))
                if not cols:
                    q = s.query
                    for t in (getattr(q, "targetList", None) or []):
                        if t.name:
                            cols.add(t.name)
                        elif isinstance(t.val, ast.ColumnRef):
                            cols.add(t.val.fields[-1].sval)
                cat[name] = cols
    return cat


def offline(verbose):
    import pglast
    from pglast import ast
    cat = schema_catalog()
    fails = 0
    rows = []
    for bid, scope, enf, sql in blocks(TESTS):
        try:
            tree = pglast.parse_sql(sql)
        except Exception as e:
            rows.append((bid, scope, "PARSE ERROR", str(e)[:70])); fails += 1; continue
        # collect aliases -> relation, then every alias.col reference
        aliases, bad, unknown_rel = {}, [], []
        for node in tree[0].stmt.traverse() if hasattr(tree[0].stmt, "traverse") else []:
            pass
        # simpler: walk via pglast's visitor
        from pglast.visitors import Visitor

        class V(Visitor):
            def visit_RangeVar(self, anc, n):
                rel = "%s.%s" % (n.schemaname or "public", n.relname)
                key = n.alias.aliasname if n.alias else n.relname
                aliases[key] = rel
                if n.schemaname and rel not in cat:
                    unknown_rel.append(rel)
            def visit_CommonTableExpr(self, anc, n):
                aliases[n.ctename] = "<cte>"
        V()(tree)

        class C(Visitor):
            def visit_ColumnRef(self, anc, n):
                f = [x.sval for x in n.fields if hasattr(x, "sval")]
                if len(f) == 2:
                    a, col = f
                    rel = aliases.get(a)
                    if rel and rel != "<cte>" and rel in cat and cat[rel] and col not in cat[rel]:
                        bad.append("%s.%s" % (a, col))
        C()(tree)
        if unknown_rel or bad:
            fails += 1
            rows.append((bid, scope, "BAD REF", ", ".join(sorted(set(unknown_rel + bad)))[:70]))
        else:
            rows.append((bid, scope, "ok", "%d relation(s)" % len([r for r in aliases.values() if r != "<cte>"])))
    print("%-10s %-11s %-11s %s" % ("id", "scope", "offline", "detail"))
    for r in rows:
        print("%-10s %-11s %-11s %s" % r)
    print("\n%d blocks, %d problems" % (len(rows), fails))
    return 1 if fails else 0


# ---------------------------------------------------------------- live

def live(dsn):
    try:
        import psycopg
    except ImportError:
        print("psycopg not installed: pip install psycopg[binary]"); return 2
    bad = 0
    with psycopg.connect(dsn) as cx, cx.cursor() as cur:
        print("%-10s %-11s %-8s %s" % ("id", "scope", "rows", "verdict"))
        for bid, scope, enf, sql in blocks(TESTS):
            cur.execute(sql)
            got = cur.fetchall()
            v = "HOLDS" if not got else "VIOLATED"
            if got: bad += 1
            if scope == "transition" and not got:
                v = "necessary-ok"
            print("%-10s %-11s %-8d %s" % (bid, scope, len(got), v))
            for w in got[:3]:
                print("           witness: %s" % (w,))
    print("\n%d violated" % bad)
    return 1 if bad else 0


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--offline", action="store_true")
    ap.add_argument("--dsn", default=os.environ.get("ARCHIPELAGO_DSN"))
    ap.add_argument("-v", action="store_true")
    a = ap.parse_args()
    sys.exit(offline(a.v) if a.offline or not a.dsn else live(a.dsn))
