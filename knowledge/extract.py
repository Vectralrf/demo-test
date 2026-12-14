"""Local document readers. No network, no execution of archive members."""
import gzip, hashlib, io, json, os, re, shutil, subprocess, zipfile
from pathlib import Path
from xml.etree import ElementTree as ET
import pypdfium2 as pdf

def read_text(b):
    if b.startswith((b'\xff\xfe', b'\xfe\xff')):
        return b.decode('utf-16',errors='replace')
    try: return b.decode('utf-8-sig')
    except UnicodeError: return b.decode('gb18030',errors='replace')

def pages(data, label=''):
    with pdf.PdfDocument(data) as doc:
        for i in range(len(doc)):
            page=doc[i]
            text=page.get_textpage()
            try: yield label,i+1,text.get_text_bounded().replace('\r','')
            finally:
                text.close()
                page.close()

def parse(path):
    ext=path.suffix.lower()
    if ext=='.pdf':
        yield from pages(path)
    elif ext=='.zip':
        total=0
        with zipfile.ZipFile(path,metadata_encoding='gb18030') as z:
            for f in z.infolist():
                name=f.filename
                suffix=Path(name).suffix.lower()
                if suffix not in ('.pdf','.docx','.txt') or f.is_dir(): continue
                total+=f.file_size
                if total>300*1024**2: raise ValueError('Archive limit exceeded')
                b=z.read(f)
                if suffix=='.pdf': yield from pages(b,name)
                elif suffix=='.docx':
                    with zipfile.ZipFile(io.BytesIO(b)) as word:
                        if word.getinfo('word/document.xml').file_size>16000000: raise ValueError('Word XML too large')
                        tree=ET.fromstring(word.read('word/document.xml'))
                        yield name,0,'\n'.join(''.join(p.itertext()) for p in tree.findall('.//{*}p'))
                else: yield name,0,read_text(b)
    elif ext=='.chm':
        import html
        exe=shutil.which('7z.exe') or str(Path(os.environ.get('ProgramFiles','C:/Program Files'))/'7-Zip/7z.exe')
        raw=subprocess.check_output([exe,'x','-so','-r',str(path),'*.htm','*.html'],timeout=150)
        for i,part in enumerate(re.split(rb'(?i)</html\s*>',raw),1):
            s=read_text(part)
            s=re.sub(r'(?is)<(script|style)\b.*?</\1>','',s)
            title=re.search(r'(?is)<title[^>]*>(.*?)</title>',s)
            s=html.unescape(re.sub('<[^>]+>',' ',s))
            if s.strip(): yield '主题%d %s'%(i,title[1].strip()[:90] if title else ''),0,' '.join(s.split())
    else:
        lines=read_text(path.read_bytes()).splitlines()
        for i in range(0,len(lines),50):
            yield f'行 {i+1}–{min(i+50,len(lines))}',0,'\n'.join(lines[i:i+50])

def digest(p):
    with p.open('rb') as stream: return hashlib.file_digest(stream,'sha256').hexdigest()

def cache_one(job):
    path,key,folder=job
    dest=folder/(key+'.gz')
    if dest.exists(): return key,'cached'
    tmp=dest.with_suffix('.'+str(os.getpid())+'.tmp')
    try:
        with gzip.open(tmp,'wt',encoding='utf8',compresslevel=2) as out:
            for item in parse(path):
                out.write(json.dumps(item,ensure_ascii=False)+'\n')
        os.replace(tmp,dest)
        return key,'new'
    except Exception as exc:
        return key,'error: '+str(exc)[:160]

def inventory(root):
    result={}
    for p in sorted(root.rglob('*')):
        if p.is_file() and p.suffix.lower() in ('.pdf','.chm','.eds','.xml','.zip','.txt') and not p.is_symlink():
            result.setdefault(digest(p),[]).append(p)
    return result

def prepare(files,home):
    from concurrent.futures import ProcessPoolExecutor
    cache=home/'cache-v1'
    cache.mkdir(exist_ok=True,parents=True)
    jobs=[(paths[0],key,cache) for key,paths in files.items()]
    jobs.sort(key=lambda j:-j[0].stat().st_size)
    with ProcessPoolExecutor(max_workers=4) as pool:
        status=dict(pool.map(cache_one,jobs))
    errors=[(files[k][0].name,v) for k,v in status.items() if v.startswith('error')]
    if errors: raise RuntimeError(errors)
    print('Documents',len(files),'new',list(status.values()).count('new'),flush=True)
    return cache

if __name__=='__main__':
    import sys
    prepare(inventory(Path(sys.argv[1])),Path(sys.argv[2]))

