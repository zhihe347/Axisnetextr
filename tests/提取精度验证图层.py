import sys,json
from pathlib import Path
sys.path.insert(0,r'F:\结构布置\08_程序与接口\依赖库')
import ezdxf
from ezdxf.path import make_path
r=Path(r'F:\EasyBIM\Axisnetextr\tests\精度修复验证');r.mkdir(exist_ok=True)
doc=ezdxf.readfile(r'F:\结构布置\02_建筑信息\01_图纸筛选与楼层对应\金堂两层示范建筑_原图转换_版本01.dxf')
lines=[]
def emit(e,inherit='',depth=0):
 if depth>8:return
 layer=e.dxf.layer
 if layer=='0' and inherit:layer=inherit
 if e.dxftype() in ('INSERT','DIMENSION'):
  try:
   for v in e.virtual_entities():emit(v,layer,depth+1)
  except Exception:pass
 elif e.dxftype() in ('LINE','LWPOLYLINE','POLYLINE'):
  try:
   pts=list(make_path(e).flattening(1))
   for a,b in zip(pts,pts[1:]):lines.append(dict(Layer=layer,X1=a.x,Y1=a.y,X2=b.x,Y2=b.y))
  except Exception:pass
for e in doc.modelspace():emit(e)
for name,x,y in [('首层',129813.232559,203123.205381),('二层',129813.232559,157540.366715)]:
 selected=[l for l in lines if all(x-2500<=l[k]<=x+20500 for k in ('X1','X2')) and all(y-2500<=l[k]<=y+11000 for k in ('Y1','Y2'))]
 (r/(name+'_图层线条.json')).write_text(json.dumps(selected,ensure_ascii=False),encoding='utf-8')
 print(name,len(selected),sum(l['Layer']=='A-Grid' for l in selected),sum(l['Layer']=='A-Wall' for l in selected))