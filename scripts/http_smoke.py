"""Synthetic development-stack acceptance. Defaults target loopback only."""
import json,urllib.request,urllib.error,uuid,argparse
from urllib.parse import urlsplit
parser=argparse.ArgumentParser();parser.add_argument('--base',default='http://127.0.0.1:8081');args=parser.parse_args()
if urlsplit(args.base).hostname not in ['127.0.0.1','localhost']:raise ValueError('This development-header smoke test is local only')
def call(path,method='GET',body=None,user=None,staff=False,key=None):
    headers={}
    if user:headers['X-Demo-User']=user
    if staff:headers['X-Demo-Role']='staff'
    if key:headers['Idempotency-Key']=key
    if body is not None:headers['Content-Type']='application/json'
    request=urllib.request.Request(args.base+path,method=method,headers=headers,data=json.dumps(body).encode() if body is not None else None)
    try:
        with urllib.request.urlopen(request,timeout=10) as response:
            data=response.read();return response.status,json.loads(data) if data else None
    except urllib.error.HTTPError as error:return error.code,None
assert call('/api/orders')[0]==401
owner='smoke-'+str(uuid.uuid4());key=str(uuid.uuid4());body={'sku':'NOTEBOOK-01','quantity':2}
status,order=call('/api/orders','POST',body,owner,key=key);assert status==200
assert call('/api/orders','POST',body,owner,key=key)[1]['id']==order['id']
assert call('/api/orders/'+order['id'],user='other-'+owner)[0]==404
assert call('/api/orders/'+order['id'],'PATCH',{'status':'Accepted','expectedVersion':1},owner)[0]==409
status,accepted=call('/api/orders/'+order['id'],'PATCH',{'status':'Accepted','expectedVersion':1},'operator',True);assert status==200 and accepted['version']==2
assert call('/api/orders/'+order['id'],'PATCH',{'status':'Cancelled','expectedVersion':1},owner)[0]==409
print(json.dumps({'order':order['id'],'checks':7,'result':'passed','scope':'local synthetic development authentication'}))
