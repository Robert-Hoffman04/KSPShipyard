#!/usr/bin/env python3
# BF32 fixture (Volumetric Asteroids): makes a shipyard-dev save from a with-mod save holding a port + claw + grappled PotatoRoid.
# Usage: python3 -I tools/bf32-fixture.py <source.sfs> <dest persistent.sfs>
class Node:
    def __init__(s,name): s.name=name; s.items=[]  # list of (key,val) or Node
    def vals(s,k): return [v for x in s.items if isinstance(x,tuple) and x[0]==k for v in [x[1]]]
    def get(s,k,d=None): v=s.vals(k); return v[0] if v else d
    def nodes(s,n=None): return [x for x in s.items if isinstance(x,Node) and (n is None or x.name==n)]
def parse(text):
    lines=text.split('\n'); root=Node('root'); st=[root]; pending=None
    for l in lines:
        t=l.strip()
        if not t: continue
        if t=='{': n=Node(pending); st[-1].items.append(n); st.append(n); pending=None; continue
        if t=='}': st.pop(); continue
        if '=' in t: k,v=t.split('=',1); st[-1].items.append((k.strip(),v.strip()))
        else: pending=t
    return root
def dump(n,ind=0,out=None):
    out=[] if out is None else out
    for x in n.items:
        if isinstance(x,tuple): out.append('\t'*ind+x[0]+' = '+x[1])
        else:
            out.append('\t'*ind+x.name); out.append('\t'*ind+'{'); dump(x,ind+1,out); out.append('\t'*ind+'}')
    return out
import sys,os
src,dst=sys.argv[1],sys.argv[2]
r=parse(open(src,encoding='utf-8-sig').read())
g=r.nodes('GAME')[0]; fs=g.nodes('FLIGHTSTATE')[0]
vs=fs.nodes('VESSEL'); v=vs[int(fs.get('activeVessel'))]
fs.items=[x for x in fs.items if not (isinstance(x,Node) and x.name=='VESSEL' and x is not v)]
fs.items=[('activeVessel','0') if isinstance(x,tuple) and x[0]=='activeVessel' else x for x in fs.items]
g.items=[x for x in g.items if not (isinstance(x,Node) and x.name=='SCENARIO' and x.get('name') in ('SCANcontroller','SpaceDustScenario'))]
g.items=[('Title','shipyard-dev-bf32') if isinstance(x,tuple) and x[0]=='Title' else x for x in g.items]
drop={'KSPTextureSwitch','SSTURecolorGUI','MechJebCore','ModuleCryoTank','CryoTankKerbalismUpdater',}
ps=v.nodes('PART')
keep=ps[:22]  # drop the six markers on the rock (placed on VA's 1 km shape)
v.items=[x for x in v.items if not (isinstance(x,Node) and x.name=='PART' and x not in keep)]
for p in keep:
    p.items=[x for x in p.items if not (isinstance(x,Node) and x.name=='MODULE' and x.get('name') in drop)]
rock=keep[21]
for m in rock.nodes('MODULE'):
    if m.get('name')=='ModuleVolumetricAsteroid': m.items=[('name','ModuleVolumetricAsteroid'),('isEnabled','True')]  # fresh: VA picks the recipe for the class C rock; the driver digs
def setv(n,k,val): n.items=[(k,val) if isinstance(x,tuple) and x[0]==k else x for x in n.items]
setv(rock,'position','0,30,0')  # 30 m out: the rock's far side is > 30 m from every other part (BF32 far-side attach); setv(rock,'mass','100'); setv(rock,'modMass','0')
for m in rock.nodes('MODULE'):
    if m.get('name')=='ModuleAsteroid': setv(m,'prefabBaseURL','Procedural/PA_C'); setv(m,'AsteroidName','Ast. BF32 (Class C)')
for m in keep[2].nodes('MODULE'):
    if m.get('name')=='ModuleGrappleNode':
        for d in m.nodes('DOCKEDVESSEL_Other'): setv(d,'vesselName','Ast. BF32 (Class C)')
for i,pos in zip((9,10,11,12),('-60,-10,0','0,70,60','60,-10,0','0,70,-60')): setv(keep[i],'position',pos)  # a tetrahedron around the rock (4 flat markers are degenerate)
ore=Node('RESOURCE'); ore.items=[('name','Ore'),('amount','300'),('maxAmount','400'),('flowState','True'),('isTweakable','True'),('hideFlow','False'),('isVisible','True'),('flowMode','Both')]
keep[6].items.append(ore)  # construction material in the cargo unit
os.makedirs(os.path.dirname(dst),exist_ok=True)
open(dst,'w',encoding='utf-8').write('\n'.join(dump(r))+'\n')
print('parts',len(v.nodes('PART')),'vessels',len(fs.nodes('VESSEL')))
