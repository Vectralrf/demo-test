"""Build a transactional, incremental, local FTS5 index."""
import argparse,gzip,json,re,sqlite3,unicodedata
from pathlib import Path
from extract import inventory,prepare

def words(s):
    for m in re.findall(r'[a-z0-9_]+|[\u3400-\u9fff]+',unicodedata.normalize('NFKC',s).lower()):
        if m[0].isascii():
            yield m
            if '_' in m: yield m.replace('_','')
        elif len(m)==1: yield m
        else:
            for i in range(len(m)-1): yield m[i:i+2]

def build(root,home):
    if not root.is_dir() or root==home or root in home.parents: raise ValueError('Choose a source folder separate from index storage')
    files=inventory(root)
    if not files: raise ValueError('No supported files; old index retained')
    cache=prepare(files,home)
    catalog={r['fileName'].casefold():r for r in json.loads(Path(__file__).with_name('catalog.json').read_text(encoding='utf8'))['items']}
    db=sqlite3.connect(home/'index.db',timeout=45)
    db.executescript("""
    CREATE TABLE IF NOT EXISTS docs(id TEXT PRIMARY KEY,title TEXT,paths TEXT,version TEXT,meta TEXT);
    CREATE TABLE IF NOT EXISTS pages(id INTEGER PRIMARY KEY,doc TEXT,part TEXT,page INTEGER,body TEXT);
    CREATE INDEX IF NOT EXISTS bydoc ON pages(doc);
    CREATE VIRTUAL TABLE IF NOT EXISTS ft USING fts5(terms,content='',tokenize="unicode61 tokenchars '_'");
    CREATE TABLE IF NOT EXISTS settings(k TEXT PRIMARY KEY,v TEXT);
    """)
    db.execute('BEGIN IMMEDIATE')
    prev=db.execute("select v from settings where k='root'").fetchone()
    if prev and prev[0]!=str(root): raise ValueError('Use a separate index directory for each source')
    old={v[0] for v in db.execute('select id from docs')}
    for k in old-files.keys():
        for rid,body in db.execute('select id,body from pages where doc=?',(k,)):
            db.execute("insert into ft(ft,rowid,terms) values('delete',?,?)",(rid,' '.join(words(body))))
        db.execute('delete from pages where doc=?',(k,))
        db.execute('delete from docs where id=?',(k,))
    for k,ps in files.items():
        paths=[p.relative_to(root).as_posix() for p in ps]
        row=catalog.get(ps[0].name.casefold(),{})
        title=row.get('title',ps[0].stem)
        meta=' '.join([title,*paths,*row.get('models',[])]).lower()
        db.execute('insert or replace into docs values(?,?,?,?,?)',(k,title,json.dumps(paths,ensure_ascii=False),row.get('version'),meta))
        if k in old: continue
        with gzip.open(cache/(k+'.gz'),'rt',encoding='utf8') as src:
            for line in src:
                part,page,body=json.loads(line)
                body=re.sub(r'(?<=[\u3400-\u9fff]) (?=[\u3400-\u9fff])','',body.replace('\x00','')).strip()
                cur=db.execute('insert into pages(doc,part,page,body) values(?,?,?,?)',(k,part,page,body))
                db.execute('insert into ft(rowid,terms) values(?,?)',(cur.lastrowid,' '.join(words(body))))
    db.execute("insert or replace into settings values('root',?)",(str(root),))
    db.execute("insert or replace into settings values('built',datetime('now'))")
    db.commit()
    print('Newly indexed',len(files.keys()-old),'total sections',db.execute('select count(*) from pages').fetchone()[0])
    db.close()

if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('source',type=Path)
    p.add_argument('home',type=Path)
    a=p.parse_args()
    build(a.source.resolve(),a.home.resolve())
