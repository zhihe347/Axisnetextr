import sys,json
from pathlib import Path
sys.path.insert(0,r'F:\PrecastSplitting\src\python')
from p5c3_contract.online_problem_builder_v013d import _joint_mandatory_positions,build_live_problem

def wall(uid,a,b,z=0):
 return {'wall_uid':uid,'axis_start_mm':dict(zip(('x','y'),a)),'axis_end_mm':dict(zip(('x','y'),b)),'length_mm':((a[0]-b[0])**2+(a[1]-b[1])**2)**.5,'bottom_elevation_mm':z,'top_elevation_mm':z+3000,'thickness_mm':200}
a=wall('a',(0,0),(6000,0));b=wall('b',(3000,0),(3000,4000));c=wall('c',(6000,0),(0,0),3000)
r=_joint_mandatory_positions([(None,a),(None,b),(None,c)],[{'lower_wall_uid':'a','upper_wall_uid':'c'}],{},2700)
assert r['a']==(3000,) and r['b']==() and r['c']==(3000,),r
print('PASS T node mandatory seam and reversed upper-floor propagation',flush=True)
graph=json.loads(Path(r'F:\PrecastSplitting\results\p5c1_building_graph\2026-09-23\20260923T031638962Z_building_coordination_graph.json').read_text(encoding='utf-8-sig'))
print('Building actual graph with node rules',flush=True)
p=build_live_problem(graph,2700)
Path(r'F:\EasyBIM\node-problem0923b.json').write_text(json.dumps(p),encoding='utf8')
print('PASS actual graph candidate generation with T nodes',flush=True)
