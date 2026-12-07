"""Wrap a reviewed version-specific upstream LBC policy in CloudFormation."""
import argparse,hashlib,json
from pathlib import Path

p=argparse.ArgumentParser();p.add_argument('policy',type=Path);p.add_argument('--sha256',required=True);p.add_argument('--output',type=Path,required=True);a=p.parse_args()
raw=a.policy.read_bytes()
if hashlib.sha256(raw).hexdigest()!=a.sha256.lower():raise SystemExit('Policy digest does not match the reviewed input')
policy=json.loads(raw)
if policy.get('Version')!='2012-10-17' or not isinstance(policy.get('Statement'),list) or not policy['Statement']:raise SystemExit('Expected an IAM permission policy with statements')
if a.output.exists():raise SystemExit('Refusing to overwrite an existing controller template')
doc={'AWSTemplateFormatVersion':'2010-09-09','Description':'Reviewed version-specific LBC access; Helm separately owns controller Kubernetes objects.',
 'Parameters':{'ClusterName':{'Type':'String'}},'Resources':{
  'ControllerPolicy':{'Type':'AWS::IAM::ManagedPolicy','Properties':{'PolicyDocument':policy}},
  'ControllerRole':{'Type':'AWS::IAM::Role','Properties':{'AssumeRolePolicyDocument':{'Version':'2012-10-17','Statement':[{'Effect':'Allow','Principal':{'Service':'pods.eks.amazonaws.com'},'Action':['sts:AssumeRole','sts:TagSession']}]},'ManagedPolicyArns':[{'Ref':'ControllerPolicy'}]}},
  'Association':{'Type':'AWS::EKS::PodIdentityAssociation','Properties':{'ClusterName':{'Ref':'ClusterName'},'Namespace':'kube-system','ServiceAccount':'aws-load-balancer-controller','RoleArn':{'Fn::GetAtt':['ControllerRole','Arn']}}}},
 'Outputs':{'ControllerRoleArn':{'Value':{'Fn::GetAtt':['ControllerRole','Arn']}}}}
a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(doc,indent=2)+'\n')
print('Prepared controller IAM/Pod Identity template from verified input. No AWS or cluster calls made.')
