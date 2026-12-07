"""Create a local required-parameter worksheet. No AWS calls or deployment."""
import argparse,json
from pathlib import Path

p=argparse.ArgumentParser();p.add_argument('template',type=Path);p.add_argument('--output',type=Path,required=True);a=p.parse_args()
if a.output.exists():raise SystemExit('Refusing to overwrite an existing reviewed worksheet')
template=json.loads(a.template.read_text())
values=[{'ParameterKey':name,'ParameterValue':'REPLACE_'+name} for name,value in template.get('Parameters',{}).items() if 'Default' not in value]
a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(values,indent=2)+'\n')
print(f'Prepared {len(values)} required placeholders. Replace with reviewed target outputs; inspect optional defaults in the template. No AWS calls made.')
