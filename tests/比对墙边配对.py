import json
from pathlib import Path
p=Path(r'F:\EasyBIM\Axisnetextr\tests\精度修复验证')
n=json.loads((p/'首层_识别结果.json').read_text())
o=json.loads(Path(r'F:\结构布置\02_建筑信息\02_墙体洞口与楼板识别\一层_墙段与洞口关联_版本02.json').read_text(encoding='utf-8-sig'))
ox,oy=o['input_origin'][:2]
from collections import Counter
print('Thickness counts',Counter(round(w['Thickness'],3) for w in n['Walls']))
for w in n['Walls']:
 l=w['Line'];h=abs(l['Y2']-l['Y1'])<.01
 c=(l['Y1']-oy) if h else (l['X1']-ox);a=l['X1']-ox if h else l['Y1']-oy;b=l['X2']-ox if h else l['Y2']-oy
 ok=any(t['ori']==('H' if h else 'V') and abs(t['c']-c)<.02 and abs(t['range'][0]-a)<.02 and abs(t['range'][1]-b)<.02 for t in o['solid_cores'])
 if not ok:print('UNMATCHED', 'H' if h else 'V',*[round(v,3) for v in (c,a,b,w['Thickness'])])