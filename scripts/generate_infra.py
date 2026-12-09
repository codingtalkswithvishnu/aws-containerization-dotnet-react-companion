"""Generate the companion's canonical JSON-form CloudFormation templates.

CloudFormation accepts JSON and YAML. JSON avoids tool-specific YAML tags here.
This generator owns these files; application Kubernetes objects have another owner.
"""
from pathlib import Path
import json

ROOT=Path(__file__).resolve().parents[1]/'infra/cloudformation'
def ref(name):return {'Ref':name}
def sub(value,variables=None):return {'Fn::Sub':value if variables is None else [value,variables]}
def attr(name,key):return {'Fn::GetAtt':[name,key]}
def join(values,delimiter=','):return {'Fn::Join':[delimiter,values]}
def resource(kind,**props):return {'Type':kind,'Properties':props}
def parameter(kind='String',**props):return {'Type':kind,**props}
def output(value):return {'Value':value}
def template(description,parameters,resources,outputs,conditions=None):
    doc={'AWSTemplateFormatVersion':'2010-09-09','Description':description,'Parameters':parameters,'Resources':resources,'Outputs':outputs}
    if conditions:doc['Conditions']=conditions
    return doc
def save(name,doc):(ROOT/name).write_text(json.dumps(doc,indent=2)+'\n')
def role(principal,policies=None,managed=None):
    props={'AssumeRolePolicyDocument':{'Version':'2012-10-17','Statement':[{'Effect':'Allow','Principal':{'Service':principal},'Action':'sts:AssumeRole'}]}}
    if policies:props['Policies']=[{'PolicyName':'scoped-access','PolicyDocument':{'Version':'2012-10-17','Statement':policies}}]
    if managed:props['ManagedPolicyArns']=[sub('arn:${AWS::Partition}:iam::aws:policy/'+p) for p in managed]
    return resource('AWS::IAM::Role',**props)
def allow(actions,resources):return {'Effect':'Allow','Action':actions,'Resource':resources}

# Network: two failure domains; one learning NAT gateway is an explicit cost/reliability tradeoff.
p={'Project':parameter(Default='everyday-shop'),'AzOne':parameter('AWS::EC2::AvailabilityZone::Name'),'AzTwo':parameter('AWS::EC2::AvailabilityZone::Name')}
r={'Vpc':resource('AWS::EC2::VPC',CidrBlock='10.40.0.0/16',EnableDnsHostnames=True,EnableDnsSupport=True,Tags=[{'Key':'Name','Value':ref('Project')}]),
   'InternetGateway':resource('AWS::EC2::InternetGateway'),
   'GatewayAttachment':resource('AWS::EC2::VPCGatewayAttachment',VpcId=ref('Vpc'),InternetGatewayId=ref('InternetGateway'))}
for name,cidr,az,public in [('PublicOne','10.40.0.0/24','AzOne',True),('PublicTwo','10.40.1.0/24','AzTwo',True),('PrivateOne','10.40.10.0/24','AzOne',False),('PrivateTwo','10.40.11.0/24','AzTwo',False)]:
    r[name]=resource('AWS::EC2::Subnet',VpcId=ref('Vpc'),CidrBlock=cidr,AvailabilityZone=ref(az),MapPublicIpOnLaunch=public,Tags=[{'Key':'kubernetes.io/role/elb' if public else 'kubernetes.io/role/internal-elb','Value':'1'}])
    r[name+'RouteTable']=resource('AWS::EC2::RouteTable',VpcId=ref('Vpc'))
    r[name+'Association']=resource('AWS::EC2::SubnetRouteTableAssociation',SubnetId=ref(name),RouteTableId=ref(name+'RouteTable'))
r['NatAddress']=resource('AWS::EC2::EIP',Domain='vpc');r['NatAddress']['DependsOn']='GatewayAttachment'
r['Nat']=resource('AWS::EC2::NatGateway',SubnetId=ref('PublicOne'),AllocationId=attr('NatAddress','AllocationId'))
for name in ['PublicOne','PublicTwo','PrivateOne','PrivateTwo']:
    route={'RouteTableId':ref(name+'RouteTable'),'DestinationCidrBlock':'0.0.0.0/0'}
    route['GatewayId' if name.startswith('Public') else 'NatGatewayId']=ref('InternetGateway' if name.startswith('Public') else 'Nat')
    r[name+'DefaultRoute']=resource('AWS::EC2::Route',**route)
    if name.startswith('Public'):r[name+'DefaultRoute']['DependsOn']='GatewayAttachment'
save('network.json',template('Everyday Shop learning network. One NAT gateway is not an AZ-resilient egress design.',p,r,{'VpcId':output(ref('Vpc')),'PublicSubnetIds':output(join([ref('PublicOne'),ref('PublicTwo')])),'PrivateSubnetIds':output(join([ref('PrivateOne'),ref('PrivateTwo')]))}))

# Separate repositories make ownership and independent retention visible.
p={'Project':parameter(Default='everyday-shop')};r={}
for name in ['Catalog','Orders','Customer','Staff','Legacy']:
    r[name]=resource('AWS::ECR::Repository',RepositoryName=sub('${Project}-'+name.lower()),ImageTagMutability='IMMUTABLE',EncryptionConfiguration={'EncryptionType':'AES256'})
    r[name]['DeletionPolicy']='Retain';r[name]['UpdateReplacePolicy']='Retain'
save('registry.json',template('Immutable application repositories. Configure registry scanning separately; retain rollback digests.',p,r,{name+'Uri':output(attr(name,'RepositoryUri')) for name in r}))

# Real sign-in: public browser client, authorization-code flow, no embedded client secret.
p={'DomainPrefix':parameter(AllowedPattern='[a-z0-9-]+'),'CallbackUrls':parameter('CommaDelimitedList'),'LogoutUrls':parameter('CommaDelimitedList')}
r={'Pool':resource('AWS::Cognito::UserPool',AdminCreateUserConfig={'AllowAdminCreateUserOnly':True},UsernameAttributes=['email'],AutoVerifiedAttributes=['email'],Policies={'PasswordPolicy':{'MinimumLength':14,'RequireLowercase':True,'RequireUppercase':True,'RequireNumbers':True,'RequireSymbols':True}},UserPoolName=sub('${AWS::StackName}-users')),
   'Client':resource('AWS::Cognito::UserPoolClient',UserPoolId=ref('Pool'),GenerateSecret=False,AllowedOAuthFlowsUserPoolClient=True,AllowedOAuthFlows=['code'],AllowedOAuthScopes=['openid'],CallbackURLs=ref('CallbackUrls'),LogoutURLs=ref('LogoutUrls'),SupportedIdentityProviders=['COGNITO'],EnableTokenRevocation=True,PreventUserExistenceErrors='ENABLED',AccessTokenValidity=15,IdTokenValidity=15,TokenValidityUnits={'AccessToken':'minutes','IdToken':'minutes'}),
   'StaffGroup':resource('AWS::Cognito::UserPoolGroup',UserPoolId=ref('Pool'),GroupName='staff'),
   'Domain':resource('AWS::Cognito::UserPoolDomain',UserPoolId=ref('Pool'),Domain=ref('DomainPrefix'))}
r['Pool']['DeletionPolicy']='Retain';r['Pool']['UpdateReplacePolicy']='Retain'
save('identity.json',template('Cognito browser identity. Create approved synthetic users and staff membership separately.',p,r,{'PoolId':output(ref('Pool')),'ClientId':output(ref('Client')),'Authority':output(sub('https://cognito-idp.${AWS::Region}.${AWS::URLSuffix}/${Pool}')),'AuthDomain':output(sub('https://${DomainPrefix}.auth.${AWS::Region}.amazoncognito.com'))}))

# RDS retains data. Runtime secrets contain only their own principal, not the admin identity.
p={'VpcId':parameter('AWS::EC2::VPC::Id'),'PrivateSubnetIds':parameter('List<AWS::EC2::Subnet::Id>'),'EngineVersion':parameter(Description='Select a currently supported PostgreSQL engine version in the target Region'),'DbClass':parameter(Default='db.t4g.micro'),'MultiAZ':parameter(Default='false',AllowedValues=['true','false'])}
r={'DatabaseGroup':resource('AWS::RDS::DBSubnetGroup',DBSubnetGroupDescription='Private database subnets',SubnetIds=ref('PrivateSubnetIds')),
   'DatabaseSecurityGroup':resource('AWS::EC2::SecurityGroup',GroupDescription='No ingress until a selected workload is connected',VpcId=ref('VpcId')),
   'Database':resource('AWS::RDS::DBInstance',Engine='postgres',EngineVersion=ref('EngineVersion'),DBInstanceClass=ref('DbClass'),AllocatedStorage='20',StorageType='gp3',DBName='shop',MasterUsername='shop_admin',ManageMasterUserPassword=True,StorageEncrypted=True,PubliclyAccessible=False,MultiAZ={'Fn::Equals':[ref('MultiAZ'),'true']},BackupRetentionPeriod=7,DeletionProtection=True,DBSubnetGroupName=ref('DatabaseGroup'),VPCSecurityGroups=[ref('DatabaseSecurityGroup')],EnableCloudwatchLogsExports=['postgresql'])}
# Intrinsic condition must be evaluated through Fn::If for an ordinary property.
r['Database']['Properties']['MultiAZ']={'Fn::If':['UseMultiAZ',True,False]}
r['Database']['DeletionPolicy']='Snapshot';r['Database']['UpdateReplacePolicy']='Snapshot'
for name in ['Catalog','Orders']:
    r[name+'Secret']=resource('AWS::SecretsManager::Secret',Description=name+' runtime database login; bootstrap SQL grants required',GenerateSecretString={'SecretStringTemplate':json.dumps({'username':name.lower()+'_runtime'}),'GenerateStringKey':'password','PasswordLength':32,'ExcludePunctuation':True})
    r[name+'Secret']['DeletionPolicy']='Retain';r[name+'Secret']['UpdateReplacePolicy']='Retain'
save('database.json',template('Private PostgreSQL and separate runtime secrets. Initialize schemas and roles before application deployment.',p,r,{'DbHost':output(attr('Database','Endpoint.Address')),'DatabaseSecurityGroupId':output(ref('DatabaseSecurityGroup')),'AdminSecretArn':output(attr('Database','MasterUserSecret.SecretArn')),'CatalogSecretArn':output(ref('CatalogSecret')),'OrdersSecretArn':output(ref('OrdersSecret'))},{'UseMultiAZ':{'Fn::Equals':[ref('MultiAZ'),'true']}}))

# A finite, separately authorized database preparation job, never a delivery stage.
p={'VpcId':parameter('AWS::EC2::VPC::Id'),'PrivateSubnetIds':parameter('List<AWS::EC2::Subnet::Id>'),'DatabaseSecurityGroupId':parameter('AWS::EC2::SecurityGroup::Id'),'DbHost':parameter(),'AdminSecretArn':parameter(),'CatalogSecretArn':parameter(),'OrdersSecretArn':parameter(),'SourceRevision':parameter(AllowedPattern='[a-f0-9]{40}',Description='Reviewed companion Git commit, never a moving branch'),'SeedSyntheticTarget':parameter(Default='false',AllowedValues=['true','false'],Description='Use true only for a fresh synthetic learning target; false for inherited-data transfer')}
r={'RunnerGroup':resource('AWS::EC2::SecurityGroup',VpcId=ref('VpcId'),GroupDescription='Database bootstrap runner; no inbound connections'),
   'DatabaseIngress':resource('AWS::EC2::SecurityGroupIngress',GroupId=ref('DatabaseSecurityGroupId'),SourceSecurityGroupId=ref('RunnerGroup'),IpProtocol='tcp',FromPort=5432,ToPort=5432),
   'Log':resource('AWS::Logs::LogGroup',LogGroupName=sub('/everyday-shop/${AWS::StackName}/bootstrap'),RetentionInDays=14)}
network_actions=['ec2:CreateNetworkInterface','ec2:DescribeDhcpOptions','ec2:DescribeNetworkInterfaces','ec2:DeleteNetworkInterface','ec2:DescribeSubnets','ec2:DescribeSecurityGroups','ec2:DescribeVpcs','ec2:DescribeRouteTables']
permissions=[allow(['logs:CreateLogStream','logs:PutLogEvents'],sub('arn:${AWS::Partition}:logs:${AWS::Region}:${AWS::AccountId}:log-group:/everyday-shop/${AWS::StackName}/bootstrap:*')),allow(['secretsmanager:GetSecretValue'],[ref('AdminSecretArn'),ref('CatalogSecretArn'),ref('OrdersSecretArn')]),allow(network_actions,'*')]
permissions.append({'Effect':'Allow','Action':'ec2:CreateNetworkInterfacePermission','Resource':sub('arn:${AWS::Partition}:ec2:${AWS::Region}:${AWS::AccountId}:network-interface/*'),'Condition':{'StringEquals':{'ec2:AuthorizedService':'codebuild.amazonaws.com'},'ArnEquals':{'ec2:Subnet':[sub('arn:${AWS::Partition}:ec2:${AWS::Region}:${AWS::AccountId}:subnet/${Subnet}',{'Subnet':{'Fn::Select':[i,ref('PrivateSubnetIds')]}}) for i in (0,1)]}}})
r['Role']=role('codebuild.amazonaws.com',permissions)
env=[{'Name':'DB_HOST','Type':'PLAINTEXT','Value':ref('DbHost')},{'Name':'DB_NAME','Type':'PLAINTEXT','Value':'shop'},{'Name':'SHOP_SEED_SYNTHETIC_TARGET','Type':'PLAINTEXT','Value':ref('SeedSyntheticTarget')}]
for name,secret,key in [('DB_ADMIN_USER','AdminSecretArn','username'),('DB_ADMIN_PASSWORD','AdminSecretArn','password'),('CATALOG_DB_PASSWORD','CatalogSecretArn','password'),('ORDERS_DB_PASSWORD','OrdersSecretArn','password')]:
    env.append({'Name':name,'Type':'SECRETS_MANAGER','Value':join([ref(secret),':'+key],'')})
r['Build']=resource('AWS::CodeBuild::Project',ServiceRole=attr('Role','Arn'),TimeoutInMinutes=15,QueuedTimeoutInMinutes=30,ConcurrentBuildLimit=1,Artifacts={'Type':'NO_ARTIFACTS'},Source={'Type':'GITHUB','Location':'https://github.com/codingtalkswithvishnu/aws-containerization-dotnet-react-companion.git','BuildSpec':'buildspec.database-bootstrap.yml','ReportBuildStatus':False},SourceVersion=ref('SourceRevision'),Environment={'Type':'LINUX_CONTAINER','ComputeType':'BUILD_GENERAL1_SMALL','Image':'aws/codebuild/standard:7.0','PrivilegedMode':True,'EnvironmentVariables':env},VpcConfig={'VpcId':ref('VpcId'),'Subnets':ref('PrivateSubnetIds'),'SecurityGroupIds':[ref('RunnerGroup')]},LogsConfig={'CloudWatchLogs':{'Status':'ENABLED','GroupName':ref('Log')}})
r['Build']['DependsOn']='DatabaseIngress'
save('database-bootstrap.json',template('Manually invoked fresh-target database bootstrap under separate authority. Supply exactly the two learning private subnets. No legacy login; seed is opt-in; never part of routine delivery.',p,r,{'ProjectName':output(ref('Build')),'BootstrapRoleArn':output(attr('Role','Arn')),'LogGroup':output(ref('Log'))}))

# ECS/Fargate application: HTTPS ALB, IP targets, separate services, explicit identities.
p={'VpcId':parameter('AWS::EC2::VPC::Id'),'PublicSubnetIds':parameter('List<AWS::EC2::Subnet::Id>'),'PrivateSubnetIds':parameter('List<AWS::EC2::Subnet::Id>'),'CertificateArn':parameter(),'DatabaseSecurityGroupId':parameter('AWS::EC2::SecurityGroup::Id'),'DbHost':parameter(),'CatalogSecretArn':parameter(),'OrdersSecretArn':parameter(),'Authority':parameter(),'ClientId':parameter(),'AuthDomain':parameter(),'DesiredCount':parameter('Number',Default=2,MinValue=1),'RepositoryPrefix':parameter(Default='everyday-shop'),'DraftsMode':parameter(Default='Disabled',AllowedValues=['Disabled','Bedrock']),'DraftsModelId':parameter(Default='')}
for name in ['Catalog','Orders','Customer','Staff']:p[name+'Image']=parameter(AllowedPattern=r'.+@sha256:[a-f0-9]{64}',Description='An approved image URI pinned by @sha256 digest')
r={'Cluster':resource('AWS::ECS::Cluster',ClusterSettings=[{'Name':'containerInsights','Value':'enabled'}]),
   'Namespace':resource('AWS::ServiceDiscovery::HttpNamespace',Name=sub('${AWS::StackName}-services')),
   'LoadBalancerSecurityGroup':resource('AWS::EC2::SecurityGroup',GroupDescription='Public HTTPS only',VpcId=ref('VpcId'),SecurityGroupIngress=[{'IpProtocol':'tcp','FromPort':443,'ToPort':443,'CidrIp':'0.0.0.0/0'}]),
   'TaskSecurityGroup':resource('AWS::EC2::SecurityGroup',GroupDescription='Only load balancer and peer service traffic',VpcId=ref('VpcId')),
   'LoadBalancerIngress':resource('AWS::EC2::SecurityGroupIngress',GroupId=ref('TaskSecurityGroup'),SourceSecurityGroupId=ref('LoadBalancerSecurityGroup'),IpProtocol='tcp',FromPort=8080,ToPort=8080),
   'PeerIngress':resource('AWS::EC2::SecurityGroupIngress',GroupId=ref('TaskSecurityGroup'),SourceSecurityGroupId=ref('TaskSecurityGroup'),IpProtocol='tcp',FromPort=8080,ToPort=8080),
   'DatabaseIngress':resource('AWS::EC2::SecurityGroupIngress',GroupId=ref('DatabaseSecurityGroupId'),SourceSecurityGroupId=ref('TaskSecurityGroup'),IpProtocol='tcp',FromPort=5432,ToPort=5432),
   'LoadBalancer':resource('AWS::ElasticLoadBalancingV2::LoadBalancer',Scheme='internet-facing',Subnets=ref('PublicSubnetIds'),SecurityGroups=[ref('LoadBalancerSecurityGroup')]),
   'ExecutionRole':role('ecs-tasks.amazonaws.com',[
       allow(['ecr:GetAuthorizationToken'],'*'),allow(['ecr:BatchCheckLayerAvailability','ecr:GetDownloadUrlForLayer','ecr:BatchGetImage'],sub('arn:${AWS::Partition}:ecr:${AWS::Region}:${AWS::AccountId}:repository/${RepositoryPrefix}-*')),
       allow(['logs:CreateLogStream','logs:PutLogEvents'],sub('arn:${AWS::Partition}:logs:${AWS::Region}:${AWS::AccountId}:log-group:/everyday-shop/${AWS::StackName}/*:*')),
       allow(['secretsmanager:GetSecretValue'],[ref('CatalogSecretArn'),ref('OrdersSecretArn')])])}
r.pop('ExecutionRole')
for name in ['Catalog','Orders','Customer','Staff']:
    r[name+'Log']=resource('AWS::Logs::LogGroup',LogGroupName=sub('/everyday-shop/${AWS::StackName}/'+name.lower()),RetentionInDays=14)
    r[name+'Role']=role('ecs-tasks.amazonaws.com')
    execution=[allow(['ecr:GetAuthorizationToken'],'*'),allow(['ecr:GetDownloadUrlForLayer','ecr:BatchGetImage'],sub('arn:${AWS::Partition}:ecr:${AWS::Region}:${AWS::AccountId}:repository/${RepositoryPrefix}-'+name.lower())),allow(['logs:CreateLogStream','logs:PutLogEvents'],sub('arn:${AWS::Partition}:logs:${AWS::Region}:${AWS::AccountId}:log-group:/everyday-shop/${AWS::StackName}/'+name.lower()+':*'))]
    if name in ['Catalog','Orders']:execution.append(allow(['secretsmanager:GetSecretValue'],ref(name+'SecretArn')))
    r[name+'ExecutionRole']=role('ecs-tasks.amazonaws.com',execution)
    env=[];secrets=[]
    if name in ['Catalog','Orders']:
        env=[{'Name':k,'Value':v} for k,v in {'ASPNETCORE_ENVIRONMENT':'Production','Auth__Authority':ref('Authority'),'Auth__ClientId':ref('ClientId'),'Auth__Domain':ref('AuthDomain'),'DB_HOST':ref('DbHost'),'DB_NAME':'shop'}.items()]
        secrets=[{'Name':'DB_USER','ValueFrom':join([ref(name+'SecretArn'),':username::'],'')},{'Name':'DB_PASSWORD','ValueFrom':join([ref(name+'SecretArn'),':password::'],'')}]
        if name=='Orders':env.append({'Name':'CatalogUrl','Value':'http://catalog:8080/'})
        if name=='Catalog':env.extend([{'Name':'Drafts__Mode','Value':ref('DraftsMode')},{'Name':'Drafts__ModelId','Value':ref('DraftsModelId')},{'Name':'AWS_REGION','Value':ref('AWS::Region')}])
    container={'Name':name.lower(),'Image':ref(name+'Image'),'Essential':True,'PortMappings':[{'ContainerPort':8080,'Protocol':'tcp','Name':'http','AppProtocol':'http'}],'LogConfiguration':{'LogDriver':'awslogs','Options':{'awslogs-group':ref(name+'Log'),'awslogs-region':ref('AWS::Region'),'awslogs-stream-prefix':name.lower(),'mode':'non-blocking','max-buffer-size':'25m'}},'ReadonlyRootFilesystem':True,'StopTimeout':45,'LinuxParameters':{'Capabilities':{'Drop':['ALL']}},'MountPoints':[{'SourceVolume':'temporary','ContainerPath':'/tmp'}]}
    if env:container['Environment']=env
    if secrets:container['Secrets']=secrets
    r[name+'Task']=resource('AWS::ECS::TaskDefinition',Cpu='512',Memory='1024',NetworkMode='awsvpc',RequiresCompatibilities=['FARGATE'],ExecutionRoleArn=attr(name+'ExecutionRole','Arn'),TaskRoleArn=attr(name+'Role','Arn'),RuntimePlatform={'OperatingSystemFamily':'LINUX','CpuArchitecture':'X86_64'},Volumes=[{'Name':'temporary'}],ContainerDefinitions=[container])
    r[name+'Target']=resource('AWS::ElasticLoadBalancingV2::TargetGroup',VpcId=ref('VpcId'),Protocol='HTTP',Port=8080,TargetType='ip',HealthCheckPath='/health/ready',Matcher={'HttpCode':'200'},TargetGroupAttributes=[{'Key':'deregistration_delay.timeout_seconds','Value':'30'}])
    connect={'Enabled':True,'Namespace':attr('Namespace','Arn')}
    if name=='Catalog':connect['Services']=[{'PortName':'http','DiscoveryName':'catalog','ClientAliases':[{'DnsName':'catalog','Port':8080}]}]
    service=resource('AWS::ECS::Service',Cluster=ref('Cluster'),TaskDefinition=ref(name+'Task'),DesiredCount=ref('DesiredCount'),LaunchType='FARGATE',PlatformVersion='LATEST',HealthCheckGracePeriodSeconds=60,DeploymentConfiguration={'DeploymentCircuitBreaker':{'Enable':True,'Rollback':True},'MinimumHealthyPercent':100,'MaximumPercent':200},NetworkConfiguration={'AwsvpcConfiguration':{'AssignPublicIp':'DISABLED','Subnets':ref('PrivateSubnetIds'),'SecurityGroups':[ref('TaskSecurityGroup')]}},LoadBalancers=[{'ContainerName':name.lower(),'ContainerPort':8080,'TargetGroupArn':ref(name+'Target')}])
    if name in ['Catalog','Orders']:service['Properties']['ServiceConnectConfiguration']=connect
    service['DependsOn']='Listener' if name=='Customer' else name+'Rule';r[name+'Service']=service
    r[name+'Scaling']=resource('AWS::ApplicationAutoScaling::ScalableTarget',MinCapacity=ref('DesiredCount'),MaxCapacity=6,ResourceId=join(['service/',ref('Cluster'),'/',attr(name+'Service','Name')],''),ScalableDimension='ecs:service:DesiredCount',ServiceNamespace='ecs')
    r[name+'ScalingPolicy']=resource('AWS::ApplicationAutoScaling::ScalingPolicy',PolicyName=name+'Cpu',PolicyType='TargetTrackingScaling',ScalingTargetId=ref(name+'Scaling'),TargetTrackingScalingPolicyConfiguration={'TargetValue':60.0,'ScaleInCooldown':120,'ScaleOutCooldown':60,'PredefinedMetricSpecification':{'PredefinedMetricType':'ECSServiceAverageCPUUtilization'}})
r['Listener']=resource('AWS::ElasticLoadBalancingV2::Listener',LoadBalancerArn=ref('LoadBalancer'),Protocol='HTTPS',Port=443,Certificates=[{'CertificateArn':ref('CertificateArn')}],SslPolicy='ELBSecurityPolicy-TLS13-1-2-2021-06',DefaultActions=[{'Type':'forward','TargetGroupArn':ref('CustomerTarget')}])
for name,target,priority,paths in [('Catalog','Catalog',10,['/api/products','/api/products/*']),('Configuration','Catalog',11,['/config.json','/staff/config.json']),('Orders','Orders',20,['/api/orders','/api/orders/*']),('Staff','Staff',30,['/staff','/staff/*'])]:
    r[name+'Rule']=resource('AWS::ElasticLoadBalancingV2::ListenerRule',ListenerArn=ref('Listener'),Priority=priority,Conditions=[{'Field':'path-pattern','PathPatternConfig':{'Values':paths}}],Actions=[{'Type':'forward','TargetGroupArn':ref(target+'Target')}])
save('ecs-fargate.json',template('Four independent Fargate services. Database/bootstrap, approved images, TLS certificate and DNS are prerequisites.',p,r,{'LoadBalancerDns':output(attr('LoadBalancer','DNSName')),'ClusterName':output(ref('Cluster')),'TaskSecurityGroupId':output(ref('TaskSecurityGroup')),'CatalogTaskRoleName':output(ref('CatalogRole'))}))

# EKS platform keeps AWS infrastructure and Kubernetes workload ownership separate.
p={'VpcId':parameter('AWS::EC2::VPC::Id'),'PrivateSubnetIds':parameter('List<AWS::EC2::Subnet::Id>'),'KubernetesVersion':parameter(AllowedPattern=r'1\.[0-9]+',Description='Select a currently supported EKS Kubernetes version'),'OperatorRoleArn':parameter(),'PublicAccessCidr':parameter(AllowedPattern=r'[0-9.]+/[0-9]+'),'DatabaseSecurityGroupId':parameter('AWS::EC2::SecurityGroup::Id'),'NodeType':parameter(Default='t3.medium')}
r={'ClusterRole':role('eks.amazonaws.com',managed=['AmazonEKSClusterPolicy']),
   'ControlPlaneLogs':resource('AWS::Logs::LogGroup',LogGroupName=sub('/aws/eks/${AWS::StackName}/cluster'),RetentionInDays=30),
   'ExtraControlPlaneSecurityGroup':resource('AWS::EC2::SecurityGroup',VpcId=ref('VpcId'),GroupDescription='Additional control plane group; EKS creates its cluster group separately'),
   'NodeRole':role('ec2.amazonaws.com',managed=['AmazonEKSWorkerNodePolicy','AmazonEC2ContainerRegistryPullOnly']),
   'CniRole':resource('AWS::IAM::Role',AssumeRolePolicyDocument={'Version':'2012-10-17','Statement':[{'Effect':'Allow','Principal':{'Service':'pods.eks.amazonaws.com'},'Action':['sts:AssumeRole','sts:TagSession']}]},ManagedPolicyArns=[sub('arn:${AWS::Partition}:iam::aws:policy/AmazonEKS_CNI_Policy')]),
   'Cluster':resource('AWS::EKS::Cluster',Name=ref('AWS::StackName'),Version=ref('KubernetesVersion'),RoleArn=attr('ClusterRole','Arn'),AccessConfig={'AuthenticationMode':'API','BootstrapClusterCreatorAdminPermissions':False},ResourcesVpcConfig={'SubnetIds':ref('PrivateSubnetIds'),'SecurityGroupIds':[ref('ExtraControlPlaneSecurityGroup')],'EndpointPrivateAccess':True,'EndpointPublicAccess':True,'PublicAccessCidrs':[ref('PublicAccessCidr')]},Logging={'ClusterLogging':{'EnabledTypes':[{'Type':x} for x in ['api','audit','authenticator','controllerManager','scheduler']]}}),
   'OperatorAccess':resource('AWS::EKS::AccessEntry',ClusterName=ref('Cluster'),PrincipalArn=ref('OperatorRoleArn'),Type='STANDARD',AccessPolicies=[{'PolicyArn':sub('arn:${AWS::Partition}:eks::aws:cluster-access-policy/AmazonEKSClusterAdminPolicy'),'AccessScope':{'Type':'cluster'}}]),
   'Nodes':resource('AWS::EKS::Nodegroup',ClusterName=ref('Cluster'),NodeRole=attr('NodeRole','Arn'),Subnets=ref('PrivateSubnetIds'),AmiType='AL2023_x86_64_STANDARD',InstanceTypes=[ref('NodeType')],ScalingConfig={'MinSize':2,'DesiredSize':2,'MaxSize':4},UpdateConfig={'MaxUnavailable':1}),
   'PodIdentityAgent':resource('AWS::EKS::Addon',ClusterName=ref('Cluster'),AddonName='eks-pod-identity-agent'),
   'Cni':resource('AWS::EKS::Addon',ClusterName=ref('Cluster'),AddonName='vpc-cni',PodIdentityAssociations=[{'RoleArn':attr('CniRole','Arn'),'ServiceAccount':'aws-node'}]),
   'CoreDns':resource('AWS::EKS::Addon',ClusterName=ref('Cluster'),AddonName='coredns'),
   'KubeProxy':resource('AWS::EKS::Addon',ClusterName=ref('Cluster'),AddonName='kube-proxy'),
   'DatabaseIngress':resource('AWS::EC2::SecurityGroupIngress',GroupId=ref('DatabaseSecurityGroupId'),SourceSecurityGroupId=attr('Cluster','ClusterSecurityGroupId'),IpProtocol='tcp',FromPort=5432,ToPort=5432)}
r['Cluster']['DependsOn']='ControlPlaneLogs';r['Cni']['DependsOn']='PodIdentityAgent';r['CoreDns']['DependsOn']='Nodes'
save('eks-platform.json',template('EKS managed-node foundation. Public API is CIDR-restricted, private API enabled. Controller/add-on preparation is separate.',p,r,{'ClusterName':output(ref('Cluster')),'ClusterArn':output(attr('Cluster','Arn')),'ClusterSecurityGroupId':output(attr('Cluster','ClusterSecurityGroupId'))}))

# A small template for learning change sets before either full platform.
save('primer-log-group.json',template('One resource teaches parameters, references, outputs and retention.',{'Environment':parameter(AllowedValues=['dev','qa','prod'],Default='dev')},{'ApplicationLog':resource('AWS::Logs::LogGroup',LogGroupName=sub('/everyday-shop/${Environment}/primer'),RetentionInDays=14)},{'LogGroupName':output(ref('ApplicationLog'))}))

# One target environment per pipeline. Account-to-account promotion is a separate reviewed design.
p={'ConnectionArn':parameter(),'FullRepositoryId':parameter(Description='owner/repository for the code-only companion'),'BranchName':parameter(Default='main'),'RepositoryPrefix':parameter(Default='everyday-shop'),'ClusterName':parameter(),'ClusterSecurityGroupId':parameter('AWS::EC2::SecurityGroup::Id'),'VpcId':parameter('AWS::EC2::VPC::Id'),'PrivateSubnetIds':parameter('List<AWS::EC2::Subnet::Id>'),'Namespace':parameter(Default='shop-dev',AllowedPattern='[a-z0-9-]+'),'TargetConfigPath':parameter(Description='Reviewed non-secret target configuration committed in the companion'),'EnvironmentName':parameter(Default='dev',AllowedValues=['dev','qa','prod'])}
bucket_arn=attr('Artifacts','Arn');objects=join([bucket_arn,'/*'],'')
ecr_arn=sub('arn:${AWS::Partition}:ecr:${AWS::Region}:${AWS::AccountId}:repository/${RepositoryPrefix}-*')
cluster_arn=sub('arn:${AWS::Partition}:eks:${AWS::Region}:${AWS::AccountId}:cluster/${ClusterName}')
network_actions=['ec2:CreateNetworkInterface','ec2:DeleteNetworkInterface','ec2:DescribeNetworkInterfaces','ec2:DescribeDhcpOptions','ec2:DescribeSecurityGroups','ec2:DescribeSubnets','ec2:DescribeVpcs','ec2:DescribeRouteTables','ec2:CreateNetworkInterfacePermission']
r={'Artifacts':resource('AWS::S3::Bucket',BucketEncryption={'ServerSideEncryptionConfiguration':[{'ServerSideEncryptionByDefault':{'SSEAlgorithm':'AES256'}}]},VersioningConfiguration={'Status':'Enabled'},PublicAccessBlockConfiguration={'BlockPublicAcls':True,'BlockPublicPolicy':True,'IgnorePublicAcls':True,'RestrictPublicBuckets':True}),
   'RunnerSecurityGroup':resource('AWS::EC2::SecurityGroup',VpcId=ref('VpcId'),GroupDescription='Dedicated delivery runner; outbound only'),
   'RunnerClusterIngress':resource('AWS::EC2::SecurityGroupIngress',GroupId=ref('ClusterSecurityGroupId'),SourceSecurityGroupId=ref('RunnerSecurityGroup'),IpProtocol='tcp',FromPort=443,ToPort=443),
   'BuildLogs':resource('AWS::Logs::LogGroup',LogGroupName=sub('/everyday-shop/${AWS::StackName}/build'),RetentionInDays=14),
   'BuildRole':role('codebuild.amazonaws.com',[
       allow(['s3:GetObject','s3:GetObjectVersion','s3:PutObject'],objects),allow(['s3:GetBucketLocation','s3:ListBucket'],bucket_arn),
       allow(['logs:CreateLogStream','logs:PutLogEvents'],join([attr('BuildLogs','Arn'),':*'],'')),
       allow(['ecr:GetAuthorizationToken'],'*'),allow(['ecr:BatchCheckLayerAvailability','ecr:InitiateLayerUpload','ecr:UploadLayerPart','ecr:CompleteLayerUpload','ecr:PutImage','ecr:DescribeImages'],ecr_arn),allow(network_actions,'*')]),
   'Build':resource('AWS::CodeBuild::Project',ServiceRole=attr('BuildRole','Arn'),Artifacts={'Type':'CODEPIPELINE'},Source={'Type':'CODEPIPELINE','BuildSpec':'buildspec.yml'},TimeoutInMinutes=30,Environment={'Type':'LINUX_CONTAINER','ComputeType':'BUILD_GENERAL1_MEDIUM','Image':'aws/codebuild/standard:7.0','PrivilegedMode':True,'EnvironmentVariables':[{'Name':'REPOSITORY_PREFIX','Value':ref('RepositoryPrefix')},{'Name':'TARGET_CONFIG_PATH','Value':ref('TargetConfigPath')}]},VpcConfig={'VpcId':ref('VpcId'),'Subnets':ref('PrivateSubnetIds'),'SecurityGroupIds':[ref('RunnerSecurityGroup')]},LogsConfig={'CloudWatchLogs':{'Status':'ENABLED','GroupName':ref('BuildLogs')}}),
   'PipelineRole':role('codepipeline.amazonaws.com',[
       allow(['s3:GetObject','s3:GetObjectVersion','s3:PutObject'],objects),allow(['s3:GetBucketLocation','s3:ListBucket'],bucket_arn),
       allow(['codeconnections:UseConnection','codestar-connections:UseConnection'],ref('ConnectionArn')),
       allow(['codebuild:StartBuild','codebuild:BatchGetBuilds'],attr('Build','Arn')),
       allow(['eks:DescribeCluster'],cluster_arn),allow(network_actions,'*'),
       allow(['logs:CreateLogGroup','logs:CreateLogStream','logs:PutLogEvents'],sub('arn:${AWS::Partition}:logs:${AWS::Region}:${AWS::AccountId}:log-group:/aws/codepipeline/*'))]),
   'DeliveryAccess':resource('AWS::EKS::AccessEntry',ClusterName=ref('ClusterName'),PrincipalArn=attr('PipelineRole','Arn'),Type='STANDARD',AccessPolicies=[{'PolicyArn':sub('arn:${AWS::Partition}:eks::aws:cluster-access-policy/AmazonEKSEditPolicy'),'AccessScope':{'Type':'namespace','Namespaces':[ref('Namespace')]}}])}
r['Artifacts']['DeletionPolicy']='Retain';r['Artifacts']['UpdateReplacePolicy']='Retain'
stages=[{'Name':'Source','Actions':[{'Name':'CompanionSource','ActionTypeId':{'Category':'Source','Owner':'AWS','Provider':'CodeStarSourceConnection','Version':'1'},'Configuration':{'ConnectionArn':ref('ConnectionArn'),'FullRepositoryId':ref('FullRepositoryId'),'BranchName':ref('BranchName'),'DetectChanges':'true'},'OutputArtifacts':[{'Name':'Source'}]}]},
        {'Name':'TestBuildAndIdentify','Actions':[{'Name':'Build','ActionTypeId':{'Category':'Build','Owner':'AWS','Provider':'CodeBuild','Version':'1'},'Configuration':{'ProjectName':ref('Build')},'InputArtifacts':[{'Name':'Source'}],'OutputArtifacts':[{'Name':'Release'}]}]},
        {'Name':'ReviewTargetRelease','Actions':[{'Name':'Approve','ActionTypeId':{'Category':'Approval','Owner':'AWS','Provider':'Manual','Version':'1'},'Configuration':{'CustomData':sub('Review image digests, tests, findings, ${EnvironmentName} target, database compatibility and release manifest before deployment.')}}]},
        {'Name':'DeployApplication','Actions':[{'Name':'EKS','ActionTypeId':{'Category':'Deploy','Owner':'AWS','Provider':'EKS','Version':'1'},'Configuration':{'ClusterName':ref('ClusterName'),'Namespace':ref('Namespace'),'ManifestFiles':'rendered.yaml','Subnets':join(ref('PrivateSubnetIds')),'SecurityGroupIds':ref('RunnerSecurityGroup')},'InputArtifacts':[{'Name':'Release'}]}]},
        {'Name':'AcceptOperatingResult','Actions':[{'Name':'VerifyAndRecord','ActionTypeId':{'Category':'Approval','Owner':'AWS','Provider':'Manual','Version':'1'},'Configuration':{'CustomData':'Confirm deployed digests, rollout, HTTPS route, synthetic authorized/refused operations, telemetry and recovery owner. Approval is an operating record, not an automated test.'}}]}]
r['Pipeline']=resource('AWS::CodePipeline::Pipeline',RoleArn=attr('PipelineRole','Arn'),PipelineType='V2',ExecutionMode='QUEUED',ArtifactStore={'Type':'S3','Location':ref('Artifacts')},Stages=stages)
r['Pipeline']['DependsOn']='DeliveryAccess'
save('eks-pipeline.json',template('Single-target EKS delivery with tests, four image builds, reviewed digests and a pre/post-deployment gate. Namespace, database secrets, controllers and target configuration are prerequisites.',p,r,{'PipelineName':output(ref('Pipeline')),'PipelineRoleArn':output(attr('PipelineRole','Arn')),'BuildRoleArn':output(attr('BuildRole','Arn')),'ArtifactBucket':output(ref('Artifacts'))}))

p={'ClusterName':parameter(),'Namespace':parameter(Default='shop-dev'),'PermittedModelArns':parameter('CommaDelimitedList',Description='Include an approved inference profile and its routed model ARNs when applicable')}
r={'CatalogRole':resource('AWS::IAM::Role',AssumeRolePolicyDocument={'Version':'2012-10-17','Statement':[{'Effect':'Allow','Principal':{'Service':'pods.eks.amazonaws.com'},'Action':['sts:AssumeRole','sts:TagSession']}]},Policies=[{'PolicyName':'approved-models','PolicyDocument':{'Version':'2012-10-17','Statement':[allow(['bedrock:InvokeModel'],ref('PermittedModelArns'))]}}]),
   'Association':resource('AWS::EKS::PodIdentityAssociation',ClusterName=ref('ClusterName'),Namespace=ref('Namespace'),ServiceAccount='catalog',RoleArn=attr('CatalogRole','Arn'))}
save('eks-ai-access.optional.json',template('Optional Catalog model access; configure Drafts__Mode and Drafts__ModelId separately. No core order authority.',p,r,{'CatalogRoleArn':output(attr('CatalogRole','Arn'))}))

p={'CatalogTaskRoleName':parameter(),'PermittedModelArns':parameter('CommaDelimitedList',Description='The approved model/profile and routed model ARNs')}
r={'ModelAccess':resource('AWS::IAM::Policy',PolicyName='approved-description-draft-models',Roles=[ref('CatalogTaskRoleName')],PolicyDocument={'Version':'2012-10-17','Statement':[allow(['bedrock:InvokeModel'],ref('PermittedModelArns'))]})}
save('ecs-ai-access.optional.json',template('Optional model permission for the existing Catalog task role. Update draft mode/model through the ECS stack separately.',p,r,{}))

# Optional operating evidence for a log group whose actual events have the documented JSON shape.
p={'ApplicationLogGroupName':parameter(),'NotificationTopicArn':parameter(Description='An approved SNS topic with a verified operating owner/subscription')}
namespace=sub('EverydayShop/${AWS::StackName}')
r={'HttpErrors':resource('AWS::Logs::MetricFilter',LogGroupName=ref('ApplicationLogGroupName'),FilterPattern='{ $.State.Status >= 500 }',MetricTransformations=[{'MetricNamespace':namespace,'MetricName':'HttpServerFailures','MetricValue':'1','DefaultValue':0,'Unit':'Count'}]),
   'LogDelivery':resource('AWS::Logs::MetricFilter',LogGroupName=ref('ApplicationLogGroupName'),FilterPattern='',MetricTransformations=[{'MetricNamespace':namespace,'MetricName':'LogRecords','MetricValue':'1','DefaultValue':0,'Unit':'Count'}]),
   'HttpErrorAlarm':resource('AWS::CloudWatch::Alarm',AlarmName=sub('${AWS::StackName}-http-errors'),AlarmDescription='Repeated HTTP server failures; inspect the actual operation and dependency boundary',Namespace=namespace,MetricName='HttpServerFailures',Statistic='Sum',Period=60,EvaluationPeriods=3,DatapointsToAlarm=2,Threshold=5,ComparisonOperator='GreaterThanOrEqualToThreshold',TreatMissingData='missing',AlarmActions=[ref('NotificationTopicArn')]),
   'MissingLogsAlarm':resource('AWS::CloudWatch::Alarm',AlarmName=sub('${AWS::StackName}-missing-logs'),AlarmDescription='Expected health/request logs absent; investigate application and telemetry delivery, not only traffic',Namespace=namespace,MetricName='LogRecords',Statistic='Sum',Period=60,EvaluationPeriods=3,Threshold=1,ComparisonOperator='LessThanThreshold',TreatMissingData='breaching',AlarmActions=[ref('NotificationTopicArn')]),
   'Dashboard':resource('AWS::CloudWatch::Dashboard',DashboardBody=sub(json.dumps({'widgets':[{'type':'metric','x':0,'y':0,'width':12,'height':6,'properties':{'title':'HTTP server failures','region':'${AWS::Region}','stat':'Sum','period':60,'metrics':[['EverydayShop/${AWS::StackName}','HttpServerFailures']]}},{'type':'metric','x':12,'y':0,'width':12,'height':6,'properties':{'title':'Log delivery (expected heartbeat)','region':'${AWS::Region}','stat':'Sum','period':60,'metrics':[['EverydayShop/${AWS::StackName}','LogRecords']]}}]})))}
save('application-observability.optional.json',template('Metric filters, dashboard and owned alarm actions for one existing JSON application log group. Thresholds are examples, not validated production objectives.',p,r,{'DashboardName':output(ref('Dashboard')),'HttpAlarmName':output(ref('HttpErrorAlarm')),'MissingTelemetryAlarmName':output(ref('MissingLogsAlarm'))}))

p={'ClusterName':parameter(),'AddonVersion':parameter(Description='Select a currently compatible amazon-cloudwatch-observability add-on version')}
r={'AgentRole':resource('AWS::IAM::Role',AssumeRolePolicyDocument={'Version':'2012-10-17','Statement':[{'Effect':'Allow','Principal':{'Service':'pods.eks.amazonaws.com'},'Action':['sts:AssumeRole','sts:TagSession']}]},ManagedPolicyArns=[sub('arn:${AWS::Partition}:iam::aws:policy/CloudWatchAgentServerPolicy')])}
log_ids=[]
for name in ['application','dataplane','host','performance']:
    key=name.title()+'Logs';log_ids.append(key)
    r[key]=resource('AWS::Logs::LogGroup',LogGroupName=sub('/aws/containerinsights/${ClusterName}/'+name),RetentionInDays=14)
r['Observability']=resource('AWS::EKS::Addon',ClusterName=ref('ClusterName'),AddonName='amazon-cloudwatch-observability',AddonVersion=ref('AddonVersion'),PodIdentityAssociations=[{'ServiceAccount':'cloudwatch-agent','RoleArn':attr('AgentRole','Arn')}])
r['Observability']['DependsOn']=log_ids
save('eks-observability.optional.json',template('Optional CloudWatch agent/Fluent Bit add-on for the managed-node EKS route. Pod Identity agent is a prerequisite. Verify actual logs/metrics and version-specific instrumentation separately.',p,r,{'AgentRoleArn':output(attr('AgentRole','Arn')),'ApplicationLogGroupName':output(ref('ApplicationLogs'))}))

p={'SourceAlarmStackName':parameter(Description='Exact application-observability stack name whose ASCII alarm names may publish')}
source_condition={'StringEquals':{'aws:SourceAccount':ref('AWS::AccountId')},'ArnLike':{'aws:SourceArn':sub('arn:${AWS::Partition}:cloudwatch:${AWS::Region}:${AWS::AccountId}:alarm:${SourceAlarmStackName}-*')}}
r={'Key':resource('AWS::KMS::Key',Description='Owned alarm-notification key',EnableKeyRotation=True,KeyPolicy={'Version':'2012-10-17','Statement':[{'Sid':'AccountAdministration','Effect':'Allow','Principal':{'AWS':sub('arn:${AWS::Partition}:iam::${AWS::AccountId}:root')},'Action':'kms:*','Resource':'*'},{'Sid':'ScopedCloudWatchPublisher','Effect':'Allow','Principal':{'Service':'cloudwatch.amazonaws.com'},'Action':['kms:Decrypt','kms:GenerateDataKey*'],'Resource':'*','Condition':source_condition}]}),
   'Topic':resource('AWS::SNS::Topic',KmsMasterKeyId=ref('Key')),
   'TopicPolicy':resource('AWS::SNS::TopicPolicy',Topics=[ref('Topic')],PolicyDocument={'Version':'2012-10-17','Statement':[{'Sid':'ScopedAlarmPublication','Effect':'Allow','Principal':{'Service':'cloudwatch.amazonaws.com'},'Action':'sns:Publish','Resource':ref('Topic'),'Condition':source_condition}]})}
r['Key']['DeletionPolicy']='Retain';r['Key']['UpdateReplacePolicy']='Retain'
save('alarm-notifications.optional.json',template('Encrypted SNS destination with scoped CloudWatch topic/key access. No subscription or message delivery is created; an approved owner must configure and verify the endpoint.',p,r,{'TopicArn':output(ref('Topic')),'KeyArn':output(attr('Key','Arn'))}))
print(f'Generated {len(list(ROOT.glob("*.json")))} templates')
