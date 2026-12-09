"""Merge reviewed digest artifacts into an ECS parameter worksheet; never call AWS."""
import argparse,json,re
from pathlib import Path

def prepare(parameters,release,definitions):
    if not isinstance(parameters,list):raise ValueError("Parameters must be a reviewed CloudFormation list")
    if not isinstance(release,dict):raise ValueError("Release must be an object with an images mapping")
    images=release.get("images",{})
    if not isinstance(images,dict):raise ValueError("Images must be a named mapping")
    names={"catalog":"CatalogImage","orders":"OrdersImage","customer":"CustomerImage","staff":"StaffImage"}
    if set(images)!=set(names):raise ValueError("Exactly four reviewed application images are required")
    pattern=r"[0-9]{12}\.dkr\.ecr\.[a-z0-9-]+\.amazonaws\.com(?:\.cn)?/[a-z0-9._/-]+@sha256:[0-9a-f]{64}"
    if any(not isinstance(v,str) or not re.fullmatch(pattern,v) for v in images.values()):raise ValueError("Use private ECR image digests, not tags or placeholders")
    output=[];seen=set()
    for entry in parameters:
        if not isinstance(entry,dict):raise ValueError("Invalid parameter entry")
        name=entry.get("ParameterKey")
        if name not in definitions or name in seen:raise ValueError("Unknown or duplicate parameter")
        if set(entry)-{"ParameterKey","ParameterValue","UsePreviousValue"}:raise ValueError("Unsupported parameter field")
        seen.add(name)
        if name not in names.values():
            value=entry.get("ParameterValue")
            if not ((isinstance(value,str) and value and not value.startswith("REPLACE_")) or (entry.get("UsePreviousValue") is True and value is None)):
                raise ValueError("Complete target values or explicitly retain previous values")
            if value is not None and "UsePreviousValue" in entry:raise ValueError("Choose a value or a previous value, not both")
            output.append(dict(entry))
    required={k for k,v in definitions.items() if "Default" not in v}-set(names.values())
    if not required<=seen:raise ValueError("Missing required target parameters")
    output.extend({"ParameterKey":parameter,"ParameterValue":images[name]} for name,parameter in names.items())
    return output

def main():
    p=argparse.ArgumentParser();p.add_argument("parameters",type=Path);p.add_argument("release",type=Path);p.add_argument("--output",required=True,type=Path);a=p.parse_args()
    if a.output.exists():raise SystemExit("Refusing to overwrite a reviewed release")
    template=Path(__file__).resolve().parents[1]/"infra/cloudformation/ecs-fargate.json"
    try:result=prepare(json.loads(a.parameters.read_text()),json.loads(a.release.read_text()),json.loads(template.read_text())["Parameters"])
    except (ValueError,KeyError,TypeError) as error:raise SystemExit(str(error))
    a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(result,indent=2)+"\n")
    print("Prepared ECS parameters. Review target values and image identities before a change set; no AWS call made.")
if __name__=="__main__":main()
