import UnityPy
from pathlib import Path
p=Path(r'C:/Program Files (x86)/Steam/steamapps/common/ZED ZONE/ZEDZONE_Data')
out=Path('.tools/dump/icon-reference'); out.mkdir(parents=True,exist_ok=True)
env=UnityPy.load(str(p/'resources.assets'))
found=[]
for o in env.objects:
 if o.type.name=='Sprite':
  d=o.read(); n=d.m_Name
  if any(s in n.lower() for s in ['med','band','aid','morph','220','221','222','223','drug','pills']):
   try:
    im=d.image; im.save(out/(n.replace('/','_')+'.png')); found.append((n,im.size))
   except Exception as e: print(n,str(e)[:90])
print(found[:150])
print('sprites',sum(o.type.name=='Sprite' for o in env.objects))
