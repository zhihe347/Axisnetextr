import sys,json,hashlib
from pathlib import Path
sys.path.insert(0,r'F:\结构布置\08_程序与接口\依赖库')
import ezdxf
from ezdxf.path import make_path
out=Path(r'F:\EasyBIM\Axisnetextr\tests\图纸向导界面验证');out.mkdir(exist_ok=True)
dwg=Path(r'F:\结构布置\01_原始资料\01_建筑图纸\副本-建环学院-金堂示范项目-建筑-P_t3.dwg')
path=Path(r'F:\结构布置\02_建筑信息\01_图纸筛选与楼层对应\金堂两层示范建筑_原图转换_版本01.dxf')
doc=ezdxf.readfile(path)
origins={'一层':(129813.232559,203123.205381),'二层':(129813.232559,157540.366715)}
def inside(x,y):
 return any(ox-3500<x<ox+22000 and oy-3500<y<oy+12500 for ox,oy in origins.values())
lines=[];labels=[]
def emit(e,depth=0):
 if depth>6:return
 kind=e.dxftype()
 if kind in ('INSERT','DIMENSION'):
  try:
   for q in e.virtual_entities():emit(q,depth+1)
  except Exception:pass
  return
 if kind in ('TEXT','MTEXT'):
  p=e.dxf.insert
  if inside(p.x,p.y):labels.append(dict(X=p.x,Y=p.y,Text=e.dxf.text if kind=='TEXT' else e.plain_text()))
  return
 if kind not in ('LINE','LWPOLYLINE','POLYLINE','ARC','CIRCLE','ELLIPSE','SPLINE'):return
 try:
  pts=list(make_path(e).flattening(25))
  for a,b in zip(pts,pts[1:]):
   if inside(a.x,a.y) and inside(b.x,b.y):lines.append(dict(X1=a.x,Y1=a.y,X2=b.x,Y2=b.y))
 except Exception:pass
for e in doc.modelspace():emit(e)
sha=hashlib.sha256(dwg.read_bytes()).hexdigest()
sources=[]
for name,(x,y) in origins.items():
 sources.append(dict(Id=name,Path=str(dwg),FileHash=sha,FloorName=name,DrawingRole='平面',MillimetresPerUnit=1,BaseX=x,BaseY=y,Scope=[x-2500,y-2500,x+20500,y+11000],MappingReviewed=True,Evidence='离线界面样例：来自已转换 DXF，不代表宿主提取验证通过'))
items=[]
for e in json.loads(Path(r'F:\EasyBIM\Axisnetextr\tests\ui-artifacts\结构布置界面样例.json').read_text(encoding='utf-8-sig')):
 g=e['Geometry']
 items.append(dict(Id=e['Id'],SourceId=e['FloorId'],Kind={'wall':'墙体','opening':'门窗洞口','slab':'楼板区域'}[e['Kind']],Coordinates=f'{g[0]},{g[1]};{g[3]},{g[4]}',Label=e['Id'],Evidence='离线显示样例，待对照原图核对',Reviewed=False))
p=dict(Version=1,Drawings=[dict(Path=str(dwg),FileHash=sha,MillimetresConfirmed=True,Lines=lines,Labels=labels)],Sources=sources,Items=items,Choices=[])
(out/'离线界面示例.json').write_text(json.dumps(p,ensure_ascii=False),encoding='utf-8')
print(f'Preview fixture: {len(lines)} lines, {len(labels)} labels, {len(items)} architectural items')