import sys, json
from pathlib import Path
sys.path.insert(0, str(Path('F:/EasyBIM/tmp/ifc-validation-deps')))
import numpy as np
import ifcopenshell, ifcopenshell.geom, ifcopenshell.validate
model=ifcopenshell.open('F:/EasyBIM/tmp/ifc-native-regression.ifc')
expected=json.loads(Path('F:/EasyBIM/tmp/ifc-native-expected.json').read_text(encoding='utf-8-sig'))
settings=ifcopenshell.geom.settings()
settings.set('use-world-coords',True)
actual={}
for product in model.by_type('IfcElement'):
    psets={}
    for relation in product.IsDefinedBy:
        if relation.is_a('IfcRelDefinesByProperties'):
            pset=relation.RelatingPropertyDefinition
            if pset.is_a('IfcPropertySet'):
                psets[pset.Name]={p.Name:p.NominalValue.wrappedValue for p in pset.HasProperties if p.is_a('IfcPropertySingleValue') and p.NominalValue is not None}
    uid=psets['Pset_EasyBIM_StructuralAnalysis']['EasyBIM_UID']
    shape=ifcopenshell.geom.create_shape(settings,product)
    vertices=np.array(shape.geometry.verts).reshape(-1,3)*1000
    faces=np.array(shape.geometry.faces).reshape(-1,3)
    a,b,c=(vertices[faces[:,i]] for i in range(3))
    volume=abs(np.einsum('ij,ij->i',a,np.cross(b,c)).sum()/6)
    actual[uid]=(vertices,volume,psets)
for row in expected:
    vertices,volume,psets=actual[row['uid']]
    assert np.allclose(vertices.min(axis=0),row['min'],atol=1e-5),row['label']+' min'
    assert np.allclose(vertices.max(axis=0),row['max'],atol=1e-5),row['label']+' max'
    assert abs(volume-row['volume'])<=max(.1,row['volume']*1e-7),(row['label'],volume,row['volume'])
    if row['label']!='slab_recess':
        assert 'Pset_EasyBIM_Construction' in psets, 'Missing detailing property set'
    print('PASS',row['label'],'bounds and volume match native solid;',volume,'mm3')
assert len(actual)==len(expected)
logger=ifcopenshell.validate.json_logger()
ifcopenshell.validate.validate(model,logger)
errors=[s for s in logger.statements if s.get('level')=='error']
if errors:
    print(json.dumps(errors,default=str,ensure_ascii=False,indent=2))
    raise AssertionError('IFC schema validation failed')
print('PASS IFC4 schema validation and external geometry readback')