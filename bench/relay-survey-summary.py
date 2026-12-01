"""Summarise a relay survey directory: per board solved / time / winning lane and the relay lane's posts and trials."""
import json,glob,sys
d0=sys.argv[1]   # directory of per-board JSON files (bench/relay-survey.sh)
tot=solved=won=ran=0
for f in sorted(glob.glob(d0+'/*.json')):
    try: d=json.load(open(f))
    except Exception as e: print(f.split('/')[-1],'bad',e); continue
    rel=None
    st=d.get('stats',{}).get('portfolio',{}) if isinstance(d.get('stats'),dict) else {}
    for k,v in st.items():
        ex=v.get('extra',{}) or {}
        if ex.get('relay'): rel=ex['relay']
        if k=='relay' and ex.get('trials') is not None: rel=ex
    if 'relay' in d and isinstance(d['relay'],dict): rel=d['relay']
    tr=[(t['from'],t['end'][:14],t.get('lane','')) for t in (rel or {}).get('trials') or []]
    tot+=1; solved+=bool(d.get('solved')); won+= d.get('strategy')=='relay'; ran+=bool(tr)
    print(f.split('/')[-1][:34].ljust(34), 'S' if d.get('solved') else '-', str(round(d.get('time_ms',0)/1000,1)).rjust(5), str(d.get('strategy')).ljust(8), 'posts',(rel or {}).get('posts'), 'trials',tr)
print('boards',tot,'solved',solved,'relay-won',won,'boards-with-trials',ran)
