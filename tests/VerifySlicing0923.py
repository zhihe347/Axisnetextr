"""Regression checks for the 2026-09-23 slicing repair; run with Python 3.10+."""
import json
import sys
from pathlib import Path
sys.path.insert(0, r"F:\PrecastSplitting\src\python")
from p5c2.slab_solver import enumerate_slab_candidates
from p5c3_contract.online_problem_builder_v013d import _slab_axis

rows = enumerate_slab_candidates(14000, [1400,2800,4300,5600,7000,8400,9800,11200,12600], beam_width=64, position_window_mm=200, min_width_mm=900, max_width_mm=2500, maximum_panel_count=7)
assert rows
for row in rows:
    assert sum(row.widths_mm) == 14000
    assert len(row.widths_mm) <= 7
    assert all(900 <= w <= 2500 for w in row.widths_mm)
print('PASS 14000 mm slab retains completable candidates within seven panels')
slab = {'slab_uid':'axis-test','corners_mm':[{'x':0,'y':0},{'x':6000,'y':0},{'x':6000,'y':4000},{'x':0,'y':4000}]}
for direction, length in [('X',4000),('Y',6000),(None,6000)]:
    slab['layout_span_direction']=direction
    assert _slab_axis(slab)[3] == length
print('PASS explicit X/Y and legacy slab split axes')
p = json.loads(Path(r'F:\EasyBIM\live-replay0923.json').read_text(encoding='utf-8-sig'))
i=p['inference']
assert i['hard_feasible'] and i['mask_violations']==0
assert i['connector_guard']['feasible'] and i['connector_guard']['failed_vertical_pair_count']==0
selected={(x['entity_kind'],x['entity_uid']):x['candidate_id'] for x in i['selections']}
for kind, key, uid, upper in [('wall','walls','wall_uid',2700),('slab','slabs','slab_uid',2500)]:
    widths=[]
    for e in p['problem'][key]:
        c=next(c for c in e['candidates'] if c['candidate_id']==selected[(kind,e[uid])])
        cuts=[0]+c['cut_positions_mm']+[e['length_mm']]
        widths.extend(b-a for a,b in zip(cuts,cuts[1:]))
    assert all(0<w<=upper+.5 for w in widths)
    if kind=='slab': assert min(widths)>=899.5
    print(f'PASS live {kind}: {len(widths)} panels, widths {min(widths)}..{max(widths)} mm')
