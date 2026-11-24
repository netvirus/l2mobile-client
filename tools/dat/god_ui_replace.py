import os,shutil,sys
from PIL import Image
G='D:/L2-MOBILE-CLIENT/tools/umodel-test/god_ui'; A='D:/L2-MOBILE-CLIENT/assets'
god={}
for p in ['L2UI_CT1','L2UI_CH3','L2UI']:
    d=f'{G}/{p}/Texture'
    for f in os.listdir(d): god.setdefault((p,f.lower()),f'{d}/{f}'); god.setdefault(('*',f.lower()),f'{d}/{f}')
apply='--apply' in sys.argv
stat={}
def do(dst,key):
    src=god.get(key) or god.get(('*',key[1]))
    s=stat.setdefault(os.path.dirname(dst).split('assets/')[1],[0,0,0,[]])
    if not src: s[2]+=1; s[3].append(os.path.basename(dst)); return
    a=Image.open(src).size; b=Image.open(dst).size
    s[0]+=1
    if a!=b: s[1]+=1
    if apply: shutil.copyfile(src,dst)
for p in ['L2UI_CT1','L2UI_CH3','L2UI']:
    for f in os.listdir(f'{A}/sys/{p}'):
        if f.endswith('.png'): do(f'{A}/sys/{p}/{f}',(p,f.lower()))
for f in os.listdir(f'{A}/ui'):
    if f.endswith('.png'): do(f'{A}/ui/{f}',('L2UI_CT1',f.lower()))
for k,(n,sz,miss,ml) in stat.items(): print(k,'replaced',n,'size changed',sz,'not in GoD',miss,ml[:12])
