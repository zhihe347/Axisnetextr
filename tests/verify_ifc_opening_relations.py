from pathlib import Path
import sys,json
sys.dont_write_bytecode=True
base=Path(__file__).resolve().parent
sys.path.insert(0,str(base.parents[1]/'tmp/ifc-validation-deps'))
import ifcopenshell as ifc
import ifcopenshell.geom,ifcopenshell.validate
import numpy as np
cfg=ifcopenshell.geom.settings()
cfg.set('use-world-coords',True)
def inspect(path, expected=None):
    m=ifc.open(str(path))
    logger=ifcopenshell.validate.json_logger()
    ifcopenshell.validate.validate(m,logger)
    result=dict(file=path.name,reader=ifc.__version__,schema=m.schema,
        errors=sum(1 for s in logger.statements if s.get('level')=='error'),
        warnings=sum(1 for s in logger.statements if s.get('level')=='warning'),
        project=m.by_type('IfcProject')[0].GlobalId,storeys=[dict(name=s.Name,elevation=s.Elevation,uid=s.GlobalId) for s in m.by_type('IfcBuildingStorey')],solids=[],voids=[])
    byId={}
    for el in m.by_type("IfcWall")+m.by_type("IfcSlab"):
        shape=ifcopenshell.geom.create_shape(cfg,el)
        v=np.asarray(shape.geometry.verts).reshape(-1,3)*1000
        f=np.asarray(shape.geometry.faces).reshape(-1,3)
        a,b,c=(v[f[:,i]] for i in range(3))
        vol=abs(float(np.einsum("ij,ij->i",a,np.cross(b,c)).sum()/6))
        info=dict(name=el.Name,uid=el.GlobalId,min=v.min(axis=0).round(4).tolist(),max=v.max(axis=0).round(4).tolist(),mm3=round(vol,4),
                  storeys=[o.RelatingStructure.Name for o in el.ContainedInStructure])
        byId[el.GlobalId]=info
        if expected:
            j=int(el.Name.split('-')[-1])-1
            ref=expected[j]
            assert np.allclose(info["min"],ref["min"]) and np.allclose(info["max"],ref["max"])
            assert abs(vol-ref["volume"])<max(.1,ref["volume"]*1e-7)
        result["solids"].append(info)
    for v in m.by_type('IfcRelVoidsElement'):
        item=v.RelatedOpeningElement
        rep=item.Representation.Representations[0]
        coords=list(rep.Items[0].Elements[0].Coordinates)
        host=byId[v.RelatingBuildingElement.GlobalId]
        info=dict(host=host["name"],opening=item.Name,representation=rep.RepresentationIdentifier,centre=coords,
               offset_outside_host_y_mm=max(0,host['min'][1]-coords[1],coords[1]-host["max"][1]))
        result['voids'].append(info)
    return result
if __name__=='__main__':
    folder=Path(sys.argv[1]).resolve()
    records=json.loads((folder/'inspection.json').read_text('utf-8-sig'))
    walls=json.loads((folder/'walls.json').read_text('utf-8-sig'))
    data={}
    for r in records:
        case=r['case']
        expected=walls+([walls[0]] if r['walls']==3 else [])
        got=inspect(folder/(case+'.ifc'),expected)
        assert got['errors']==0 and got['warnings']==0, (case,got['errors'],got['warnings'])
        assert len(got['storeys'])==r['storeys']
        assert len(got['voids'])==r['written']
        assert all(v['host']=='WALL-0001' and v['offset_outside_host_y_mm']==0 for v in got['voids'])
        assert all(len(s['storeys'])==1 for s in got['solids'])
        data[case]=got
    a,b,c=data['split'],data['split-repeat'],data['other-project']
    assert [(s['name'],s['elevation']) for s in a['storeys']]==[('首层',0),('二层',3300)]
    assert [v['storeys'] for v in a['solids']]==[['首层'],['二层']]
    assert a['project']==b['project']!=c['project']
    assert a['storeys']==b['storeys']
    assert set(t['uid'] for t in a['storeys']).isdisjoint(t['uid'] for t in c['storeys'])
    assert a['solids']==b['solids']
    assert data['analysis']['storeys'][0]['name']=='Structural Model'
    assert data['unassigned']['solids'][1]['storeys']==['楼层待核']
    assert data['pair']['voids'][0]['centre']==[1250,0,1050]
    assert data['reverse']['voids']==data['aligned']['voids']
    assert sum(len(r['solids']) for r in data.values())==37
    (folder/'readback.json').write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding='utf-8')
    print('PASS',len(data),'IFC4 exports, 37 solids, storey assignment, project identity, hole relations')
