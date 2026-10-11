import json,sys
from pathlib import Path
sys.path.insert(0,r'F:\PrecastSplitting\src\python')
from p5c3_contract.online_problem_builder_v013d import _joint_mandatory_positions
p=json.loads(Path(r'F:\EasyBIM\live-replay0923b.json').read_text(encoding='utf-8-sig'));i=p['inference'];print('feasible',i['hard_feasible'],'mask',i['mask_violations'],'vertical',i['connector_guard'])
g=json.loads(Path(r'F:\PrecastSplitting\results\p5c1_building_graph\2026-09-23\20260923T031638962Z_building_coordination_graph.json').read_text(encoding='utf-8-sig'))
raw=[(st,w) for st in g['wall_stacks'] for w in st['physical_walls']]
nodes=_joint_mandatory_positions(raw,p['problem']['vertical_pairs'],{},2700)
sel={(x['entity_kind'],x['entity_uid']):x['candidate_id'] for x in i['selections']}
node_count=0
for kind,key,uid,limit in [('wall','walls','wall_uid',2700),('slab','slabs','slab_uid',2500)]:
 widths=[]
 for e in p['problem'][key]:
  c=next(c for c in e['candidates'] if c['candidate_id']==sel[(kind,e[uid])]);cuts=[0]+c['cut_positions_mm']+[e['length_mm']];widths += [b-a for a,b in zip(cuts,cuts[1:])]
  if kind=='wall':
   for n in nodes[e[uid]]:
    assert any(abs(n-cut)<=1 for cut in c['cut_positions_mm']),(e[uid],n,c['cut_positions_mm']);node_count+=1
 assert max(widths)<=limit+.5
 print(kind,len(widths),min(widths),max(widths))
print('PASS selected node seams',node_count)
r=i['slab_refinement'];print('coordinated',r['maximum_coordinated_wall_slab_offset_mm'],'conflicts',r['conflict_exempt_projection_count'],'allmax',r['maximum_boundary_aware_wall_slab_offset_mm'])
