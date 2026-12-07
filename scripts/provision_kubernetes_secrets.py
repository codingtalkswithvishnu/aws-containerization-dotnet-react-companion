"""An operator-run secret delivery helper; captures values and never prints them.

Requires prior platform preparation and explicit account/context expectations.
The returned Kubernetes object is sent over stdin, not written to a release file.
"""
import argparse,base64,json,subprocess,re

def command(args):return subprocess.check_output(args,text=True)
parser=argparse.ArgumentParser();parser.add_argument('--account',required=True);parser.add_argument('--cluster',required=True);parser.add_argument('--context',required=True);parser.add_argument('--namespace',required=True);parser.add_argument('--region',required=True);parser.add_argument('--catalog-secret',required=True);parser.add_argument('--orders-secret',required=True);args=parser.parse_args()
if not re.fullmatch(r'[a-z0-9-]+',args.namespace):raise ValueError('Invalid namespace')
account=json.loads(command(['aws','sts','get-caller-identity','--output','json']))['Account']
if account!=args.account:raise RuntimeError('Wrong AWS account')
if command(['kubectl','config','current-context']).strip()!=args.context:raise RuntimeError('Wrong Kubernetes context')
cluster=json.loads(command(['aws','eks','describe-cluster','--name',args.cluster,'--region',args.region,'--output','json']))['cluster']
view=json.loads(command(['kubectl','--context',args.context,'config','view','--minify','--output','json']))
if cluster['arn'].split(':')[4]!=args.account or view['clusters'][0]['cluster']['server']!=cluster['endpoint']:raise RuntimeError('Context does not reach the reviewed cluster')
for name,arn in [('catalog',args.catalog_secret),('orders',args.orders_secret)]:
    # Enforce the selected account/Region and a Secrets Manager object reference.
    parts=arn.split(':')
    if len(parts)<7 or parts[2]!='secretsmanager' or parts[3]!=args.region or parts[4]!=args.account:raise ValueError('Secret is outside the reviewed target')
    secret=json.loads(json.loads(command(['aws','secretsmanager','get-secret-value','--secret-id',arn,'--region',args.region,'--output','json']))['SecretString'])
    data={key:base64.b64encode(secret[key].encode()).decode() for key in ['username','password']}
    obj={'apiVersion':'v1','kind':'Secret','metadata':{'name':name+'-database','namespace':args.namespace},'type':'Opaque','data':data}
    subprocess.run(['kubectl','--context',args.context,'apply','--server-side','--field-manager=shop-secret-provisioner','-f','-'],input=json.dumps(obj),text=True,check=True,stdout=subprocess.DEVNULL)
    print(f'Updated {name}-database in the reviewed namespace; values not printed.')
