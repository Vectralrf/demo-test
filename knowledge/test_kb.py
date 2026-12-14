"""Run with python -X utf8 test_kb.py. Uses only synthetic documents."""
from pathlib import Path
from tempfile import TemporaryDirectory
from build import build
from server import connect,dispatch

if __name__=='__main__':
    with TemporaryDirectory() as temp:
        root=Path(temp)/'docs'
        root.mkdir()
        home=Path(temp)/'data'
        a=root/'sample.txt'
        a.write_text('AX123 电机报警',encoding='utf8')
        b=root/'copy.txt'
        b.write_bytes(a.read_bytes())
        build(root,home)
        db=connect(home)
        assert dispatch(db,'kb_status',{})['documents']==1
        assert len(dispatch(db,'kb_search',{'query':'电机报警'}))==1
        db.close()
        b.rename(root/'other.txt')
        a.write_text('新内容 ALM02',encoding='utf8')
        build(root,home)
        db=connect(home)
        assert dispatch(db,'kb_search',{'query':'ALM02'})[0]['file']=='sample.txt'
        assert dispatch(db,'kb_search',{'query':'AX123'})[0]['file']=='other.txt'
        db.close()
        (root/'other.txt').rename(root/'other.ignored')
        build(root,home)
        db=connect(home)
        assert not dispatch(db,'kb_search',{'query':'AX123'})
        assert dispatch(db,'kb_status',{})['documents']==1
        db.close()
        print('PASS incremental, duplicate, rename and removal')
