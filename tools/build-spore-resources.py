#!/usr/bin/env python3
"""Build immutable PNG packs and append-only metadata from the user's ZIP.
No scripts/configs in the ZIP are executed. Mask maps and duplicate pixels are not shop items.
"""
import argparse,colorsys,hashlib,io,json,re,zipfile
from pathlib import Path
from PIL import Image
ROOT=Path(__file__).resolve().parents[1]
TAG='spores-20261017-v2'
BASE=ROOT/'unity_ball/Assets/Ball/Runtime/Resources/Art/Spores'
FEATURED={'bz_sf3485':'蓝晶小幽灵','bz_sf3973':'霜冠骑士','bz_sf6532':'微笑花园','bz_sf724':'奶酪小鼠','bz_sf2126':'紫星软糖',
 'bz_sf6695':'星眸黑猫','bz_sf5323':'幻紫宝石','bz_sf6543':'月夜皇冠','bz_sf5377':'傲娇黑猫','bz_sf6170':'金橙钻石',
 'bz_sf353':'彩虹魔方','bz_sf1654':'海盐弯月','bz_sf5107':'星光纸船','bz_sf4845':'冰莲','bz_sf6184':'金莲',
 'bz_sf5861':'云朵水母','bz_sf6519':'樱粉星章','bz_sf3748':'年糕小兔','bz_sf1122':'冰晶蛛网','bz_sf4515':'青蛙吐司',
 'bz_sf4021':'风中叶','bz_sf5633':'樱色流星','bz_sf945':'金闪闪','bz_sf840':'霓虹星','bz_sf3889':'奶油小白兔',
 'bz_sf1409':'独角恶魔','bz_sf487':'福气满满','bz_sf4042':'星环独眼','bz_sf5705':'像素墨镜','bz_sf4305':'酷酷猫',
 'bz_sf2943':'奶油月牙','bz_sf1931':'储蓄小猪','bz_sf5518':'海蓝旋涡','bz_sf3030':'奶酪方块','bz_sf5275':'太空旅人',
 'bz_sf3925':'薄荷软星','bz_sf3186':'小柴','bz_sf15':'机灵柴犬','bz_sf5256':'晶莹水泡','bz_sf5910':'活力汽水',
 'bz_sf5899':'赞一个','bz_sf5509':'灯火','bz_sf3836':'蓝色双生兔','bz_sf3607':'甜心小蜜蜂','bz_sf3738':'星际飞碟',
 'bz_sf1058':'航海家','bz_sf1410':'小鱼饼','bz_sf954':'蓝色团子','bz_sf6691':'云纹圆章','bz_sf3370':'红纸飞机'}
CATEGORIES=[('rose','樱色'),('sun','暖阳'),('forest','森野'),('ocean','海盐'),('violet','幻紫'),('snow','霜白'),('shadow','星墨'),('rainbow','虹彩')]
def sha(data):return hashlib.sha256(data).hexdigest()
def natural(name):return tuple((1,int(t)) if t.isdigit() else (0,t) for t in re.split(r'(\d+)',name))
def style(im):
 pixels=[p for p in im.resize((24,24)).getdata() if p[3]>100]
 if not pixels:return 'snow'
 hs=[]
 for r,g,b,a in pixels:
  h,s,v=colorsys.rgb_to_hsv(r/255,g/255,b/255);hs.append((h,s,v))
 sat=sum(v[1] for v in hs)/len(hs);val=sum(v[2] for v in hs)/len(hs)
 if sat<.18:return 'shadow' if val<.45 else 'snow'
 colorful=[h for h,s,v in hs if s>.35 and v>.3];bins=len({int(h*8)%8 for h in colorful})
 if bins>=6:return 'rainbow'
 r=sum(p[0]*p[3] for p in pixels);g=sum(p[1]*p[3] for p in pixels);b=sum(p[2]*p[3] for p in pixels)
 h,_,_=colorsys.rgb_to_hsv(r,g,b)
 return 'rose' if h<.08 or h>=.91 else 'sun' if h<.19 else 'forest' if h<.47 else 'ocean' if h<.69 else 'violet'
def build(source,out):
 out.mkdir(parents=True,exist_ok=True);prior_path=BASE/'remote-catalog.json';prior=json.loads(prior_path.read_text())['items'] if prior_path.exists() else [];base=json.loads((BASE/'catalog.json').read_text())['items']
 if len(base)!=71:raise ValueError('Expected original 71-item stable catalog')
 raw={};images={};aliases={};excluded=[];known={};new=[]
 with zipfile.ZipFile(source) as z:
  for file in z.infolist():
   if file.is_dir():continue
   name=file.filename
   if Path(name).name!=name or not re.fullmatch(r'bz_[A-Za-z0-9_]+\.png',name) or file.file_size>524288:raise ValueError('Unsafe source entry: '+name)
   if name.endswith('_mask.png'):excluded.append(name);continue
   b=z.read(file);im=Image.open(io.BytesIO(b)).convert('RGBA')
   if im.size not in ((128,128),(256,256)):raise ValueError('Unexpected PNG dimensions')
   raw[Path(name).stem]=b;images[Path(name).stem]=im
  for item in base:
   b=raw[item['resource']]
   if sha(b)!=item['sourceSha256']:raise ValueError('An existing skin changed: '+item['resource'])
   known[(images[item['resource']].size,sha(images[item['resource']].tobytes()))]=item['id']
  for item in prior:
   if item['resource'] not in raw or sha(raw[item['resource']])!=item['sha256']:raise ValueError('Previously published skin is missing or changed')
  resources=[item['resource'] for item in prior]+[r for r in sorted(raw,key=natural) if r not in {i['resource'] for i in prior}]
  for resource in resources:
   im=images[resource];key=(im.size,sha(im.tobytes()))
   if resource in {x['resource'] for x in base}:continue
   if key in known:aliases[resource]=known[key];continue
   idx=len(base)+len(new);known[key]=idx
   category=style(im);code=re.search(r'(\d+)(?:_\d+)?$',resource);suffix=code.group(1) if code else str(idx)
   catName=dict(CATEGORIES)[category];name=FEATURED.get(resource,catName+'·'+suffix.zfill(4))
   bucket=int(sha(raw[resource])[:8],16)%100
   rarity=0 if bucket<45 else 1 if bucket<75 else 2 if bucket<91 else 3 if bucket<99 else 4
   price=[600,1200,2400,4800,8000][rarity]
   new.append(dict(id=idx,name=name,resource=resource,category=category,rarity=rarity,price=price,featured=resource in FEATURED,
     metric='shop',target=0,task='星豆商店兑换',bytes=len(raw[resource]),sha256=sha(raw[resource]),width=im.width,height=im.height))
 packs=[];at=0
 while at<len(new):
  group=[];total=0
  while at<len(new) and (not group or total+new[at]['bytes']<8*1048576):
   item=new[at];item['pack']=len(packs);group.append(item);total+=item['bytes'];at+=1
  filename=f'spores-{len(packs):02d}.zip';p=out/filename
  with zipfile.ZipFile(p,'w',compression=zipfile.ZIP_STORED) as z:
   for item in group:
    info=zipfile.ZipInfo(f"{item['id']}.png",date_time=(2026,10,17,0,0,0));info.compress_type=zipfile.ZIP_STORED
    z.writestr(info,raw[item['resource']])
  packs.append(dict(id=len(packs),file=filename,bytes=p.stat().st_size,sha256=sha(p.read_bytes()),
    url=f'https://gitcode.com/qq_40677486/balls/releases/download/{TAG}/{filename}'))
 # Sixty optional, explicit achievement redemptions. All still purchasable.
 metrics=[('matches','完成匹配对局',[5,10,20,40,80,120,180,250,400,600],'局'),
 ('teams','完成团战匹配',[3,8,15,30,60,90,120,180,250,400],'局'),
 ('freeWins','自由模式夺冠',[1,3,5,10,20,30,50,75,100,150],'次'),
 ('teamWins','团战模式夺冠',[1,3,5,10,20,30,50,75,100,150],'次'),
 ('ingestions','累计吞噬球球',[20,50,100,250,500,1000,2000,4000,8000,15000],'个'),
 ('eliminations','累计淘汰对手',[3,8,15,30,60,100,180,300,500,1000],'人')]
 candidates=[n for n in new if n['featured']]+[n for n in new if not n['featured']]
 for i,item in enumerate(candidates[:60]):
  metric,label,thresholds,unit=metrics[i//10];target=thresholds[i%10]
  item.update(achievementMetric=metric,achievementTarget=target,achievementTask=f'{label} {target}{unit}')
 manifest=dict(schemaVersion=1,catalogVersion=TAG,baseCount=71,baseIdentity=sha(json.dumps([(i['id'],i['resource'],i['sourceSha256']) for i in base],separators=(',',':')).encode()),
   total=71+len(new),packs=packs,items=new)
 text=json.dumps(manifest,ensure_ascii=False,separators=(',',':'))+'\n'
 (out/'spores.json').write_text(text);(BASE/'remote-catalog.json').write_text(text)
 server=[{k:v for k,v in i.items() if k not in ['bytes','sha256','width','height','pack']} for i in new]
 (ROOT/'server/business/src/spore-remote-catalog.ts').write_text('// Generated immutable IDs from tools/build-spore-resources.py.\nexport const REMOTE_SPORES = '+json.dumps(server,ensure_ascii=False,separators=(',',':'))+';\n')
 report=dict(source=str(source),sourceSHA=sha(source.read_bytes()),sourceFiles=len(raw)+len(excluded),basePreserved=71,newItems=len(new),total=manifest['total'],
   excludedMasks=excluded,duplicateAliases=aliases,packs=packs,manifestSHA=sha(text.encode()),downloadBytes=sum(p['bytes'] for p in packs),achievementAlternatives=60)
 (out/'audit.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n')
 print(json.dumps({k:report[k] for k in ['sourceFiles','basePreserved','newItems','total','downloadBytes','achievementAlternatives']},ensure_ascii=False))
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('source',type=Path);p.add_argument('--out',type=Path,required=True);p.add_argument('--version',default=TAG);a=p.parse_args();
 if not re.fullmatch(r'spores-\d{8}-v\d+',a.version):raise ValueError('Invalid resource version')
 TAG=a.version;build(a.source,a.out)
