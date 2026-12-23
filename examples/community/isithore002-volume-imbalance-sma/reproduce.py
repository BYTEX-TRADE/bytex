"""Reproduce the C# candidate with a newly generated native trade catalog."""
import argparse,json,pathlib,subprocess,shutil,sys,time
P=pathlib.Path(__file__).resolve().parent
a=argparse.ArgumentParser()
a.add_argument("--repo",type=pathlib.Path,required=True)
a.add_argument("--work",type=pathlib.Path,required=True)
a.add_argument("--dotnet",default="dotnet")
args=a.parse_args()
repo=args.repo.resolve(); work=args.work.resolve()
work.mkdir(parents=True,exist_ok=False)
cli=repo/"src/Bytex.Cli/bin/Debug/net10.0/bytex.dll"
def run(name,cmd):
    path=work/(name+".log")
    with path.open("w",encoding="utf-8") as out:
        out.write(subprocess.list2cmdline([str(c) for c in cmd])+"\n");out.flush()
        r=subprocess.run([str(c) for c in cmd],cwd=work,stdout=out,stderr=subprocess.STDOUT)
    print(name,r.returncode,flush=True)
    if r.returncode:raise SystemExit(r.returncode)
for f in ("Candidate.csproj","CrossStrategy.cs","backtest.json"):shutil.copy2(P/f,work/f)
shutil.copytree(P/"benchmark",work/"benchmark")
# Separate build directories avoid both projects sharing default obj/bin.
tools=work/"tools";tools.mkdir()
for f in ("Program.cs","TapeTools.csproj"):shutil.copy2(P/"tools"/f,tools/f)
shutil.copy2(P/"tools/verify_aggregation.py",work/"verify_aggregation.py")
run("build-candidate",[args.dotnet,"build","Candidate.csproj",f"-p:BytexBin={cli.parent}","-p:NuGetAudit=false","-p:RestoreSources="])
run("build-generator",[args.dotnet,"build","tools/TapeTools.csproj",f"-p:BytexBin={cli.parent}","-p:NuGetAudit=false","-p:RestoreSources="])
for mode in ("generate","probe"):run(mode,[args.dotnet,"tools/bin/Debug/net10.0/TapeTools.dll",mode])
run("aggregation",[sys.executable,"verify_aggregation.py"])
for v,folder in (("A","benchmark/"),("B","")):
    for n in (1,2):
        cfg=json.loads((work/(folder+"backtest.json")).read_text())
        cfg["outputDirectory"]=f"./results/{v}-{n}"
        f=work/f"{v}-{n}.json";f.write_text(json.dumps(cfg,indent=2))
        run(f"backtest-{v}-{n}",[args.dotnet,cli,"--plugins","./bin/Debug/net10.0","backtest","--config",f.name])
