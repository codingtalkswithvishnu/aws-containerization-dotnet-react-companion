"""Render one target's reviewed, non-secret release configuration into manifests."""
import argparse,json,re,sys
from pathlib import Path
import yaml

def render(config,allow_example=False):
    namespace=config['namespace']
    if not re.fullmatch(r'[a-z0-9](?:[-a-z0-9]{0,61}[a-z0-9])?',namespace):raise ValueError('Invalid namespace')
    for name in ['catalog','orders','customer','staff']:
        if not re.fullmatch(r'[^\s]+@sha256:[a-f0-9]{64}',config['images'][name]):raise ValueError('Images must use immutable digests')
    if not allow_example:
        if config['hostname'].endswith('.invalid') or any(str(config[key]).startswith('replace-') for key in ['dbHost','clientId']):raise ValueError('Replace example target values before preparing a deployment')
        if not config['authority'].startswith('https://') or not config['authDomain'].startswith('https://'):raise ValueError('HTTPS identity endpoints required')
    def meta(name):return {'name':name,'namespace':namespace}
    docs=[]
    autoscaled=config.get('autoscaledServices',[])
    if not isinstance(autoscaled,list) or any(name not in ['catalog','orders','customer','staff'] for name in autoscaled):raise ValueError('autoscaledServices must name known application services')
    for name in ['catalog','orders','customer','staff']:
        docs.append({'apiVersion':'v1','kind':'ServiceAccount','metadata':meta(name),'automountServiceAccountToken':False})
        environment=[]
        if name in ['catalog','orders']:
            values={'ASPNETCORE_ENVIRONMENT':'Production','DB_HOST':config['dbHost'],'DB_NAME':'shop','Auth__Authority':config['authority'],'Auth__ClientId':config['clientId'],'Auth__Domain':config['authDomain']}
            if name=='orders':values['CatalogUrl']='http://catalog:8080/'
            if name=='catalog' and config.get('drafts'):
                draft=config['drafts']
                if draft['mode']!='Bedrock' or not draft['modelId'] or not draft['region']:raise ValueError('Explicit Bedrock model and Region required')
                values.update({'Drafts__Mode':'Bedrock','Drafts__ModelId':draft['modelId'],'AWS_REGION':draft['region']})
            environment=[{'name':k,'value':v} for k,v in values.items()]
            environment += [{'name':env,'valueFrom':{'secretKeyRef':{'name':name+'-database','key':key}}} for env,key in [('DB_USER','username'),('DB_PASSWORD','password')]]
        container={'name':name,'image':config['images'][name],'ports':[{'name':'http','containerPort':8080}],'resources':{'requests':{'cpu':'250m','memory':'256Mi'},'limits':{'cpu':'1','memory':'512Mi'}},'securityContext':{'runAsNonRoot':True,'runAsUser':1654 if name in ['catalog','orders'] else 101,'allowPrivilegeEscalation':False,'readOnlyRootFilesystem':True,'capabilities':{'drop':['ALL']}},'startupProbe':{'httpGet':{'path':'/health/live','port':'http'},'periodSeconds':2,'failureThreshold':30},'livenessProbe':{'httpGet':{'path':'/health/live','port':'http'},'periodSeconds':10,'failureThreshold':3},'readinessProbe':{'httpGet':{'path':'/health/ready','port':'http'},'periodSeconds':5,'timeoutSeconds':2,'failureThreshold':3},'volumeMounts':[{'name':'temporary','mountPath':'/tmp'}]}
        if environment:container['env']=environment
        pod={'serviceAccountName':name,'automountServiceAccountToken':False,'terminationGracePeriodSeconds':45,'securityContext':{'seccompProfile':{'type':'RuntimeDefault'}},'topologySpreadConstraints':[{'maxSkew':1,'topologyKey':'topology.kubernetes.io/zone','whenUnsatisfiable':'ScheduleAnyway','labelSelector':{'matchLabels':{'app':name}}}],'containers':[container],'volumes':[{'name':'temporary','emptyDir':{'sizeLimit':'128Mi'}}]}
        docs.append({'apiVersion':'apps/v1','kind':'Deployment','metadata':meta(name),'spec':{'replicas':2,'revisionHistoryLimit':3,'progressDeadlineSeconds':300,'strategy':{'type':'RollingUpdate','rollingUpdate':{'maxSurge':1,'maxUnavailable':0}},'selector':{'matchLabels':{'app':name}},'template':{'metadata':{'labels':{'app':name}},'spec':pod}}})
        if name in autoscaled:docs[-1]['spec'].pop('replicas')
        docs.append({'apiVersion':'v1','kind':'Service','metadata':meta(name),'spec':{'selector':{'app':name},'ports':[{'port':8080,'targetPort':'http','name':'http'}]}})
        docs.append({'apiVersion':'policy/v1','kind':'PodDisruptionBudget','metadata':meta(name),'spec':{'maxUnavailable':1,'selector':{'matchLabels':{'app':name}}}})
    paths=[('/api/products','catalog'),('/api/orders','orders'),('/config.json','catalog'),('/staff/config.json','catalog'),('/staff','staff'),('/','customer')]
    docs.append({'apiVersion':'networking.k8s.io/v1','kind':'Ingress','metadata':{**meta('shop'),'annotations':{'alb.ingress.kubernetes.io/scheme':'internet-facing','alb.ingress.kubernetes.io/target-type':'ip','alb.ingress.kubernetes.io/certificate-arn':config['certificateArn'],'alb.ingress.kubernetes.io/listen-ports':'[{"HTTPS":443}]','alb.ingress.kubernetes.io/healthcheck-path':'/health/ready','alb.ingress.kubernetes.io/success-codes':'200'}},'spec':{'ingressClassName':'alb','rules':[{'host':config['hostname'],'http':{'paths':[{'path':path,'pathType':'Prefix','backend':{'service':{'name':service,'port':{'number':8080}}}} for path,service in paths]}}]}})
    return docs

if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('configuration',type=Path);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--allow-example',action='store_true',help='Render invalid example endpoints for static inspection only');args=parser.parse_args()
    documents=render(json.loads(args.configuration.read_text()),args.allow_example);args.output.parent.mkdir(parents=True,exist_ok=True)
    args.output.write_text(yaml.safe_dump_all(documents,sort_keys=False))
    print(f'Rendered {len(documents)} objects for review; no cluster calls made.')
