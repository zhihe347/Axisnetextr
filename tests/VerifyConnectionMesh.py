"""Independent triangle/segment checks on solids from VerifyConnectionGeometry.ps1."""
import collections, csv, json, math, sys
from pathlib import Path
import numpy as np

def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))

def mesh(path):
    return {k:np.array(v).reshape((-1,3,3)) for k,v in read(path).items()}

def hits(tri,p,n,lo,hi):
    # A segment crossing an actual triangle is stronger evidence than a bounding box test.
    a=p+n*lo
    b=p+n*hi
    t=tri[((tri.max(axis=1)>=np.minimum(a,b)-1e-7)&(tri.min(axis=1)<=np.maximum(a,b)+1e-7)).all(axis=1)]
    if not len(t):return []
    e=t[:,1]-t[:,0]
    f=t[:,2]-t[:,0]
    h=np.cross(n,f)
    prod=lambda x,y:(x*y).sum(axis=1)
    det=prod(e,h)
    ok=abs(det)>1e-10
    if not ok.any():return []
    det=det[ok]
    v=p-t[ok,0]
    q=np.cross(v,e[ok])
    u=prod(v,h[ok])/det
    r=prod(q,n)/det
    z=prod(f[ok],q)/det
    return sorted(set(round(x,4) for x in z[(u>=-1e-7)&(r>=-1e-7)&(u+r<=1.0000001)&(z>=lo)&(z<=hi)]))

def check_ring(tri,centre,norm,r,s,radius):
    # At each angular sector a ray must meet the machined bore wall at
    # the inscribed 16-sided profile, in addition to the axial clearance test.
    local=tri[((tri.max(axis=1)>=centre-(radius+1)) & (tri.min(axis=1)<=centre+(radius+1))).all(axis=1)]
    if not len(local): return list(range(16))
    a=local[:,0]
    e=local[:,1]-a
    f=local[:,2]-a
    v=centre-a
    q=np.cross(v,e)
    angles=(np.arange(16)+.453)*math.pi/8
    normals=np.cos(angles)[:,None]*r+np.sin(angles)[:,None]*s
    h=np.cross(normals[:,None],f[None,:])
    det=(e*h).sum(axis=2)
    ok=abs(det)>1e-10
    det[~ok]=1.
    u=(v*h).sum(axis=2)/det
    w=(q*normals[:,None]).sum(axis=2)/det
    z=(f*q).sum(axis=1)/det
    wall=ok & (u>=-1e-7)&(w>=-1e-7)&(u+w<=1.0000001)
    wall &= (z>=radius*math.cos(math.pi/16)-.003) & (z<=radius+.003)
    return np.where(~wall.any(axis=1))[0].tolist()

def verify(path,baseline=False):
    ps=read(path/"plates.json")
    stock=mesh(path/"stock.json")
    bodies=mesh(path/"bodies.json")
    steel=mesh(path/"steel.json")
    holes=[(i,p,h) for i,p in enumerate(ps) for h in p["holes"]]
    P=np.array([h["P"] for i,p,h in holes])
    N=np.array([h["N"] for i,p,h in holes])
    D=np.array([p["diameter"] for i,p,h in holes])
    IDs=np.array([i for i,p,h in holes])
    mismatches=[]
    pairs=[]
    errors=[]
    for j,(i,p,h) in enumerate(holes):
        d=P-P[j]
        lent=d@N[j]
        delta=np.linalg.norm(d-lent[:,None]*N[j],axis=1)
        same=(D==D[j])&(IDs!=i)&(np.abs(N@N[j]+1)<1e-8)&(lent>0.0001)&(delta<0.001)
        # Horizontal wall bores must share the pierced wall, vertical bores the pierced slab.
        # Two distant walls can both support the same slab and have parallel rows.
        cand=[]
        for t in np.where(same)[0]:
            other=holes[t][1]
            if p['group'] and other['group'] and p['group']!=other['group']:continue
            for uid in set(p['owners'])&set(other['owners']):
                z=hits(stock[uid],P[j],N[j],-60,float(lent[t])+60)
                if len(z)>1 and z[0]<.01 and z[-1]>=lent[t]-.01:
                    cand.append(int(t))
                    break
        if len(cand)!=1:
            mismatches.append(dict(at=P[j].tolist(),index=j,plates=[i]+[holes[t][0] for t in cand]))
        elif cand[0]>j:
            t=cand[0]
            pairs.append((j,t,float(lent[t]),float(delta[t])))
    through=0
    samples=0
    bore_errors=[]
    for j,t,length,error in pairs:
        i,p,h=holes[j]
        k,q,g=holes[t]
        owners=set(p['owners'])&set(q['owners'])
        normal=N[j]
        r=np.array([0.,0.,1.]) if abs(normal[2])<.5 else np.array([1.,0.,0.])
        r=np.cross(normal,r)
        r/=np.linalg.norm(r)
        s=np.cross(normal,r)
        # In addition to the bore centre sample four off-axis lines at 70% of radius.
        checks=[P[j]+axis*D[j]*.35 for axis in [np.zeros(3),r,-r,s,-s]]
        ok=True
        anchor=False
        for uid in sorted(owners):
            at=hits(stock[uid],P[j],normal,-55,length+55)
            if len(at)>1 and min(at)<length/2 and max(at)>length/2:anchor=True
        if not anchor:
            bore_errors.append(dict(which="missing host",index=j,plate=i,peer=k,at=P[j].tolist()))
            ok=False
        for uid in [p['id'],q['id']]+sorted(owners):
            is_steel=uid in steel
            tri=steel[uid] if is_steel else bodies[uid]
            for pt in checks:
                samples+=1
                cut=hits(tri,pt,normal,-8,length+8)
                if cut:
                    bore_errors.append(dict(which="steel" if is_steel else "concrete",id=uid,index=j,plate=i,peer=k,at=pt.tolist(),depths=cut))
                    ok=False
                    break
        if ok:through+=1
    ring_checks=0
    ring_errors=[]
    for j,t,length,error in pairs:
        i,p,h=holes[j]
        k,q,g=holes[t]
        owners=set(p['owners'])&set(q['owners'])
        norm=N[j]
        r=np.array([0.,0.,1.]) if abs(norm[2])<.5 else np.array([1.,0.,0.])
        r=np.cross(norm,r)
        r/=np.linalg.norm(r)
        s=np.cross(norm,r)
        sections=[('A',steel[p['id']],P[j]),('B',steel[q['id']],P[t])]
        for uid in sorted(owners):
            at=hits(stock[uid],P[j],norm,-55,length+55)
            if len(at)>1 and min(at)<length/2 and max(at)>length/2:
                sections.extend((frac,bodies[uid],P[j]+norm*length*frac) for frac in (.25,.5,.75))
        for loc,tri,point in sections:
            missing=check_ring(tri,point,norm,r,s,D[j]/2)
            ring_checks+=16
            if missing:
                ring_errors.append(dict(index=j,plates=[i,k],part=p['kind'],peer=q['kind'],
                                        axis=norm.tolist(),section=loc,centre=point.tolist(),missing=missing))
    (path/'ring-check.json').write_text(json.dumps(dict(tests=ring_checks,errors=ring_errors),
                                                   ensure_ascii=False,indent=1),encoding='utf8')
    print('Ring checks',ring_checks,'bad sections',len(ring_errors),
          collections.Counter((e['part'],e['peer'],e['section']) for e in ring_errors))
    # These rows use the geometry returned by the CAD kernel. Preserve full precision
    # in the checks and round only the coordinates printed in the review tables.
    with (path/'hole-pairs.csv').open('w',encoding='utf-8-sig',newline='') as output:
        table=csv.writer(output)
        table.writerow(['对孔序号','钢板A序号','钢板B序号','钢板A','钢板B','孔径(mm)',
                        'A孔心X','A孔心Y','A孔心Z','B孔心X','B孔心Y','B孔心Z',
                        '两板孔心距(mm)','横向偏差(mm)','实体抽检'])
        kind={'EbStraightPlate':'直钢板','EbLShapedPlate':'转角钢板','EbCoverPlate':'盖板',
              'EbSlabPlate':'楼板钢板','EbVerticalLPlate':'墙板与楼板连接钢板'}
        failed={e['index'] for e in bore_errors+ring_errors}
        for index,(j,t,length,error) in enumerate(pairs,1):
            a,p,_=holes[j]
            b,q,_=holes[t]
            table.writerow([index,a+1,b+1,kind.get(p['kind'],p['kind']),kind.get(q['kind'],q['kind']),D[j],
                            *np.round(P[j],4),*np.round(P[t],4),round(length,4),round(error,8),
                            '需检查' if j in failed else '中心及四周畅通'])
    recess=[]
    cover_checks=0
    surface_checks=0
    for i,p in enumerate(ps):
        if p["kind"]!="EbCoverPlate":continue
        cover_checks+=1
        centre,direction,norm=np.array(p['points'])[:3]
        d=direction-centre
        d/=np.linalg.norm(d)
        n=norm-centre
        n/=np.linalg.norm(n)
        e=np.cross(n,d)
        # The actual steel must sit at the bottom of the design pocket.
        coords=steel[p["id"]].reshape(-1,3)-centre
        ranges=[(float((coords@v).min()),float((coords@v).max())) for v in (d,e,n)]
        if ranges[-1][0]<-.01 or abs(ranges[-1][1]-p['depth'])>.01:
            recess.append(dict(plate=i,reason="exposure",bounds=ranges))
        for x in (0,ranges[0][0]+.5,ranges[0][1]-.5):
            for y in (0,ranges[1][0]+.5,ranges[1][1]-.5):
                pos=centre+d*x+e*y
                eligible=[uid for uid in p['owners'] if any(abs(t)<.01 for t in hits(stock[uid],pos,n,-1,1))]
                surface_checks+=1
                if not eligible:
                    recess.append(dict(plate=i,reason="outside host",position=pos.tolist()))
                    continue
                for uid in eligible:
                    h=hits(bodies[uid],pos,n,-.1,p['depth']+.1)
                    if not h or abs(h[0]-p['depth'])>.01:
                        recess.append(dict(plate=i,reason="depth / skin",position=pos.tolist(),hits=h))
    result=dict(plates=len(ps),walls_and_slabs=len(bodies),holes=len(holes),pairs=len(pairs),
                unambiguous_pairs=through,max_offset_mm=max((x[-1] for x in pairs),default=None),
                ray_checks=samples,ring_checks=ring_checks,ring_errors=len(ring_errors),cover_plates=cover_checks,surface_checks=surface_checks,
                mismatches=mismatches,bore_errors=bore_errors,recess_errors=recess)
    (path/'mesh-check.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
    print({k:(len(v) if isinstance(v,list) else v) for k,v in result.items()})
    for bad in (mismatches,bore_errors,recess):
        if bad:print(bad[:2])
    if not baseline:
        assert len(holes)>0 and len(holes)==2*through and not (mismatches or bore_errors or recess or ring_errors)
    return result
if __name__=='__main__':
    verify(Path(sys.argv[1]),'--baseline' in sys.argv)
