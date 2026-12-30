#!/usr/bin/env python3
"""Build one MC release bundle with separate game and experimental directories."""
from pathlib import Path, PurePosixPath
import argparse,hashlib,json,os,re,shutil,subprocess,sys,tempfile,uuid,zipfile
from mc_public import Policy, check_index, check_archive
from package_mc_network import (LEGACY_HASH, check_ocm_api, file_hash, legacy_plugins,
                                rebuild_combat, rebuild_standalone, stage_network)
from deployment_guide import copy_deployment_guide, documentation_outputs

ROOT=Path(__file__).resolve().parents[1]
MC=ROOT/'mc'
POLICY=Policy((MC/'publication.json').read_bytes())
FIXED_TIME=(2026,1,1,0,0,0)
EXCLUDED={'.local-maps','build','dist','bin','obj','.gradle','.kotlin','.cache','.runtime','.assets','runtime','__pycache__','playerdata','logs','checks','.git','node_modules'}
FORBIDDEN={'server.properties','ops.json','whitelist.json','usercache.json','banned-ips.json','banned-players.json',
           '.env','caoren_config.json','ecosystem.config.cjs','agents.md'}
PRIVATE_DIRS=EXCLUDED|{'private','exports','player-stats','stats','advancements','world','world_nether','world_the_end'}
PRIVATE_SUFFIXES={'.pem','.key','.pfx','.db','.sqlite','.sqlite3','.log','.bak'}

def is_private(relative):
    parts=tuple(part.lower() for part in relative.parts)
    if not parts:
        return True
    name=parts[-1]
    return (POLICY.restricted(relative) or name in FORBIDDEN or name.startswith('.env.') or '.previous.' in name
            or any(part in PRIVATE_DIRS or part.startswith(('backup_', 'backup-')) for part in parts)
            or relative.suffix.lower() in PRIVATE_SUFFIXES)
TEXT={'.tsv','.java','.kt','.kts','.py','.ps1','.sh','.bat','.json','.mcfunction','.mcmeta','.md','.txt','.yml','.yaml','.xml','.properties','.toml','.gradle','.pom','.conf','.csv'}

def digest(raw): return hashlib.sha256(raw).hexdigest()
def is_source_file(relative, *, mc_root=True):
    if mc_root and not POLICY.allows(relative): return False
    relative=Path(relative);parts=relative.parts
    if parts and parts[0] == 'minigames': return False
    retired = ('cushion-wars/cushion-wars-a/src/round-a/', 'cushion-wars/cushion-wars-a/maps/',
               'cushion-wars/cushion-wars-a/deploy/server/cw-autoverify/',
               'cushion-wars/cushion-wars-a/deploy/server/cw-maptest/')
    if relative.as_posix().startswith(retired): return False
    if (len(parts) == 4 and parts[:3] == ('cushion-wars','cushion-wars-a','tools')
            and parts[3] in {'gen_map.py','layout.py','verify_map.py','build_pack.py'}): return False
    if is_private(relative): return False
    if relative.as_posix() == 'cushion-wars/cushion-wars-b/deploy/map.conf.example': return True
    if relative.suffix.lower()=='.jar': return tuple(parts[-3:])==('gradle','wrapper','gradle-wrapper.jar')
    return relative.suffix.lower() in TEXT|{'.png','.svg'} or relative.name in {'LICENSE','LICENCE','LISENCE','NOTICE','gradlew','mapctl','mcctl','.gitignore','.gitattributes','.editorconfig'}
def safe_relative(relative):
    value=str(relative).replace(os.sep,'/')
    if PurePosixPath(value).is_absolute() or '..' in PurePosixPath(value).parts or '\\' in value or ':' in value: raise ValueError('Unsafe package path')
    return value
def imported_current_paths(manifest,layout):
    def current(original):
        if original in layout['paths']: return layout['paths'][original]
        for prefix,replacement in layout['prefixes'].items():
            if original.startswith(prefix): return replacement+original[len(prefix):]
        return original
    return {current(entry['path']) for entry in manifest['files']
            if entry['path'] not in layout.get('excludedPaths', {})
            and not any(entry['path'].startswith(prefix) for prefix in layout.get('excludedPrefixes', {}))}
def source_files(root):
    root=root.resolve()
    if root != MC and root.is_relative_to(MC) and not POLICY.allows(root.relative_to(MC) / 'pack.mcmeta'):
        raise ValueError('Unapproved MC source directory')
    try:
        repo=Path(subprocess.check_output(['git','rev-parse','--show-toplevel'],cwd=root,encoding='utf-8').strip()).resolve()
        scope=root.relative_to(repo).as_posix()
        entries=subprocess.check_output(['git','ls-tree','-rz','--name-only','HEAD','--',scope],cwd=repo).decode('utf-8').split('\0')
        subprocess.run(['git','diff','--quiet','HEAD','--',scope],cwd=repo,check=True)
    except (OSError, subprocess.CalledProcessError) as exc:
        raise ValueError('Packaging requires a committed Git snapshot of the source') from exc
    selected=[]
    for entry in filter(None, entries):
        candidate=repo/entry
        relative=candidate.relative_to(root)
        if not is_source_file(relative, mc_root=root == MC):
            continue
        if not candidate.is_file() or candidate.resolve()!=candidate:
            raise ValueError('Package source contains a link or missing file')
        selected.append(candidate)
    return sorted(selected)
def write_zip(files,output):
    if output.exists(): raise FileExistsError(output.name)
    output.parent.mkdir(parents=True,exist_ok=True)
    with output.open('xb') as target,zipfile.ZipFile(target,'w',zipfile.ZIP_DEFLATED) as z:
        for name,raw,executable in files:
            info=zipfile.ZipInfo(safe_relative(name),date_time=FIXED_TIME);info.compress_type=zipfile.ZIP_DEFLATED
            info.external_attr=(0o755 if executable else 0o644)<<16
            z.writestr(info,raw)
def pack_datapack(source,output):
    if not (source/'pack.mcmeta').is_file() or not (source/'data').is_dir(): raise ValueError('Data-pack root has no metadata or data directory')
    files=[]
    for path in source_files(source):
        raw=path.read_bytes()
        if path.suffix.lower() in TEXT: raw=raw.decode('utf-8-sig').replace('\r\n','\n').encode('utf-8')
        files.append((path.relative_to(source).as_posix(),raw,False))
    write_zip(files,output)
def write_bundle(stage,output,version,provenance):
    if output.exists(): raise FileExistsError(output.name)
    rows=[];files=[]
    for path in sorted(stage.rglob('*')):
        if not path.is_file() or path.name=='package-manifest.json': continue
        if path.is_symlink() or not path.resolve().is_relative_to(stage.resolve()): raise ValueError('Bundle file escapes staging root')
        name=safe_relative(path.relative_to(stage).as_posix());raw=path.read_bytes()
        POLICY.check_bundle(name)
        check_archive(name, raw)
        rows.append({'path':name,'size':len(raw),'sha256':digest(raw)})
        executable=name.endswith('.sh') or path.name in {'mapctl','mcctl','gradlew'}
        files.append((name,raw,executable))
    modules = ['CushionWarsA','CushionWarsRealtime','CrossEraExperiments','CrossEraCombat','SpiritSky']
    if 'network' in provenance:
        modules.extend(['VelocityEntry', 'Lobby', 'BedWars'])
        modules.extend("CaotaiCupGamemode_" + mode for mode in provenance['network']['optionalGames'])
    manifest = {'version': version, 'modules': modules, 'provenance': provenance, 'files': rows}
    raw=(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n').encode('utf-8')
    (stage/'package-manifest.json').write_bytes(raw);files.append(('package-manifest.json',raw,False))
    write_zip(files,output)
def copy(source,target,lf=False):
    if target.exists(): raise FileExistsError(target)
    target.parent.mkdir(parents=True,exist_ok=True)
    raw=source.read_bytes()
    target.write_bytes(raw.replace(b'\r\n',b'\n') if lf else raw)
def validate_plugin(file,name,version=None,expected_sha=None):
    if expected_sha and digest(file.read_bytes())!=expected_sha.lower(): raise ValueError('Plugin artifact SHA-256 differs')
    with zipfile.ZipFile(file) as z:
        if z.testzip() is not None: raise ValueError('Plugin CRC failed')
        for entry in z.infolist():
            relative=PurePosixPath(entry.filename)
            safe_relative(relative)
            if is_private(relative):
                raise ValueError('Plugin artifact contains private runtime data')
        descriptor=z.read('plugin.yml').decode('utf-8-sig')
        def field(key):
            match=re.search(r'^'+key+r':\s*([^\r\n]+)',descriptor,re.M)
            return match.group(1).strip().strip('\"\'') if match else ''
        if field('name')!=name or (version and field('version')!=version): raise ValueError('Plugin identity/version differs')
        if field('main').replace('.','/')+'.class' not in z.namelist(): raise ValueError('Plugin main class absent')
def compile_probe(work, *, mc=MC, libraries=None):
    classes=work/'probe-classes';classes.mkdir()
    jars=sorted((libraries or mc/'cushion-wars/cushion-wars-a/plugin/lib').glob('*.jar'))
    if not jars: raise ValueError('Prepare JDK 25 and the documented Paper API compile dependencies first')
    sources=sorted((mc/'cross-era-pvp/stage03/src/main/java').rglob('*.java'))
    with (work/'probe-build.log').open('wb') as log:
        subprocess.run(['javac','-encoding','UTF-8','--release','25','-cp',os.pathsep.join(str(p) for p in jars),'-d',str(classes),*[str(p) for p in sources]],check=True,stdout=log,stderr=subprocess.STDOUT)
        resources=mc/'cross-era-pvp/stage03/src/main/resources'
        for file in resources.rglob('*'):
            if file.is_file():
                target=classes/file.relative_to(resources);target.parent.mkdir(parents=True,exist_ok=True)
                target.write_bytes(file.read_bytes().replace(b'${version}',b'0.0.1-stage03'))
        output=work/'CrossEraProbe-0.0.1-stage03.jar'
        subprocess.run(['jar','--create','--file',str(output),'--date=2026-01-01T00:00:00Z','-C',str(classes),'.'],check=True,stdout=log,stderr=subprocess.STDOUT)
    validate_plugin(output,'CrossEraProbe','0.0.1-stage03')
    return output

def stage_cushion_datapacks(mc,stage):
    base=mc/'cushion-wars/cushion-wars-a'
    # The plugin owns board geometry. Keep rules and the Esc menu installed together.
    for name in ('cw-entry','cw-maps-menu'):
        pack_datapack(base/'deploy/server'/name,stage/'cushion-wars/cushion-wars-a/datapacks'/(name+'.zip'))
    pack_datapack(base/'prototypes/round-a-p0',stage/'cushion-wars/cushion-wars-a/diagnostics/datapacks/cw-p0-probes.zip')
    pack_datapack(base/'deploy/server/cw-maps-menu',stage/'shared/datapacks/cw-maps-menu.zip')

def checked_source_commit(root):
    guide = json.loads((root / 'scripts/deployment-guide-manifest.json').read_text(encoding='utf-8-sig'))
    scope = ['mc', 'scripts/mc_public.py', 'scripts/package-caoren-mc.py', 'scripts/package_mc_network.py',
             'scripts/deployment_guide.py', 'scripts/deployment-guide-manifest.json', 'LICENSE',
             'LICENSES/Legacy-MIT.txt', *guide['files'], *guide['installationSources']]
    if subprocess.check_output(['git', 'status', '--porcelain', '-uall', '--', *scope], cwd=root):
        raise ValueError('Commit the MC sources, packaging scripts and deployment guide before packaging')
    return subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=root, text=True).strip()


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--version',required=True)
    parser.add_argument('--purpur-libraries', type=Path, help='Purpur 26.4.1 build 2668 libraries')
    parser.add_argument('--velocity', type=Path, help='Velocity 4.4.1 build 1 JAR')
    parser.add_argument('--checker-qual', type=Path, help='Checker Qual for proxy event tests')
    parser.add_argument('--legacy-bundle', type=Path, help='Pre-2.10 only: pinned v2.7.2 MC ZIP')
    parser.add_argument('--paper-libraries', type=Path, help='Paper 26.3 build 223 compile libraries')
    parser.add_argument('--ocm-jar', type=Path, help='Compile-only OldCombatMechanics v2.8.0 API JAR')
    parser.add_argument('--output-root', type=Path, default=ROOT)
    args=parser.parse_args()
    if not re.fullmatch(r'v\d+\.\d+\.\d+',args.version): raise ValueError('Use a concrete vX.Y.Z release version')
    version = tuple(map(int, args.version[1:].split('.')))
    network = version >= (2, 9, 0)
    current = version >= (2, 10, 0)
    if network and (not args.purpur_libraries or not args.velocity):
        parser.error("2.9+ requires --purpur-libraries and --velocity")
    if current and (args.legacy_bundle or not args.paper_libraries or not args.ocm_jar):
        parser.error("2.10+ requires --paper-libraries and --ocm-jar, not --legacy-bundle")
    if not current and (args.ocm_jar or (args.paper_libraries and not args.legacy_bundle)):
        parser.error("Before 2.10 use --legacy-bundle with --paper-libraries, not --ocm-jar")
    for key, value in vars(args).items():
        if isinstance(value, Path):
            setattr(args, key, value.resolve())
    check_index(ROOT)
    documentation_outputs(ROOT, args.version, 'mc/INSTALL.md')
    if network:
        initial_commit = checked_source_commit(ROOT)
    output=args.output_root/'release-output'/('CaotaiCupMC-服务器内容-'+args.version+'.zip')
    if output.exists(): raise FileExistsError(output.name)
    if current:
        check_ocm_api(args.ocm_jar)
    work = args.output_root / "release-build" / ("mc-package-" + uuid.uuid4().hex)
    work.mkdir(parents=True)
    selected = source_files(MC)
    stage = work / "stage"
    stage.mkdir()
    imported = json.loads((MC / "source-manifest.json").read_text(encoding="utf-8-sig"))
    names = {p.relative_to(MC).as_posix() for p in selected}
    layout = json.loads((MC / "source-layout.json").read_text(encoding="utf-8"))
    if not imported_current_paths(imported, layout).issubset(names):
        raise ValueError("Source selection omitted an imported file")
    for file in selected:
        copy(file, stage / "source" / file.relative_to(MC))
    if current:
        sources = stage / "source"
        jars = rebuild_standalone([sources / name for name in sorted(names)], sources,
                                  work, args.paper_libraries)
        cushion = jars["CushionWarsProbe-0.1.0.jar"]
        realtime = jars["CushionWarsRealtime-0.1.0.jar"]
        spirit = jars["CaorenSpiritSky.jar"]
        combat = rebuild_combat(stage / "source", work, args.paper_libraries, args.ocm_jar)
        probe = compile_probe(work, mc=stage / "source", libraries=args.paper_libraries)
    elif args.legacy_bundle:
        cushion, realtime, combat, spirit, probe = legacy_plugins(
            args.legacy_bundle, selected, MC, work, args.paper_libraries)
    else:
        cushion = MC / "cushion-wars/cushion-wars-a/dist/CushionWarsProbe-0.1.0.jar"
        realtime = MC / "cushion-wars/cushion-wars-b/dist/CushionWarsRealtime-0.1.0.jar"
        combat = MC / "cross-era-pvp/combat/build/libs/CrossEraCombat-0.1.0-dev.jar"
        spirit_root = MC / "spirit-sky/plugin/build"
        spirit = Path((spirit_root / "latest.txt").read_text(encoding="utf-8").strip()) / "CaorenSpiritSky.jar"
        if not spirit.resolve().is_relative_to(spirit_root.resolve()):
            raise ValueError("Spirit Sky artifact escapes build root")
        probe = compile_probe(work)
    validate_plugin(cushion, "CushionWarsProbe", "0.1.0")
    validate_plugin(realtime, "CushionWarsRealtime", "0.1.0")
    validate_plugin(combat, "CrossEraCombat", "0.1.0-dev")
    validate_plugin(spirit, "CaorenSpiritSky", "0.1.0")
    validate_plugin(probe, "CrossEraProbe", "0.0.1-stage03")
    with zipfile.ZipFile(spirit) as archive:
        if any("RuntimeBoot" in name for name in archive.namelist()):
            raise ValueError("Do not distribute Spirit Sky runtime test plugin")
    copy_deployment_guide(ROOT, stage, args.version, 'mc/INSTALL.md')
    copy(cushion,stage/'cushion-wars/cushion-wars-a/plugins'/cushion.name)
    copy(realtime,stage/'cushion-wars/cushion-wars-b/plugins'/realtime.name)
    (stage/'cushion-wars/cushion-wars-b/README.md').write_text('坐垫战争即时制 B，本地自动验证通过，真实服务端与玩家验收待完成。需要 Java 25、Paper API 26.3，主命令 /cwb；仅在显式设置 -Dcw.map=cushion-wars-b 且配置有效时启用。不要同时启用 A 与 B。完整配置与安装条件见 ../../source/cushion-wars/cushion-wars-b/README.md。\n',encoding='utf-8')
    stage_cushion_datapacks(MC,stage)
    copy(spirit,stage/'spirit-sky/plugins/CaorenSpiritSky.jar')
    copy(MC/'spirit-sky/map-template.json',stage/'spirit-sky/map-template.json')
    (stage/'spirit-sky/README.md').write_text('灵空战锋 v0.1：Paper 26.3 / Java 25，正式4v4，支持管理员少人数测试。默认世界未配置，不自动开局。原创地图模板由管理员自行准备，并按 map-template.json 核对 SHA-256；不覆盖已有玩家世界。完整安装、规则和验证边界见 ../source/spirit-sky/README.md。八人真实客户端、长期性能和平衡仍待验收。\n',encoding='utf-8')
    for name in ['mapctl','mcctl']: copy(MC/'cushion-wars/cushion-wars-a/deploy/server'/name,stage/'shared/tools'/name,lf=True)
    copy(probe,stage/'experiments/cross-era/plugins'/probe.name)
    copy(combat,stage/'experiments/cross-era/plugins'/combat.name)
    for example in ['combat-config.yml','ocm-config.yml']:
        copy(MC/'cross-era-pvp/combat/examples'/example,stage/'experiments/cross-era/examples'/example)
    packs=MC/'cross-era-pvp/stage02/datapacks'
    for folder in sorted(packs.iterdir()):
        if folder.is_dir() and (folder/'pack.mcmeta').is_file(): pack_datapack(folder,stage/'experiments/cross-era/datapacks'/(folder.name+'.zip'))
    (stage/'experiments/cross-era/README.md').write_text('研究与观察原型，默认不启用。新增阶段04 CrossEraCombat 管理插件，需要单独准备 OCM v2.8.0；配置示例仅供手动核对，不自动覆盖现有配置。阶段03探针和阶段02数据包继续保留。当前未完成真实战斗与原版对照，不代表已还原旧版战斗。按单实例、只启用当前地图插件的边界选择安装，详见 ../../source/cross-era-pvp/combat/README.md。OCM 完整参考源码、原许可及构建入口位于 ../../source/third-party/old-combat-mechanics/；本包不提供 OCM 组合 JAR。\n',encoding='utf-8')
    copy(ROOT/'LICENSE', stage/'LICENSE')
    copy(ROOT/'LICENSES/Legacy-MIT.txt', stage/'LICENSES/Legacy-MIT.txt')
    for source,name in [(MC/'bedwars/LICENSE','AGPL-3.0-only.txt'),(MC/'platform/LICENSE','MPL-2.0.txt'),(MC/'third-party/old-combat-mechanics/LICENCE','OldCombatMechanics-MPL-2.0.txt'),(MC/'third-party/gradle-wrapper-LICENSE.txt','Gradle-Wrapper-LICENSE.txt')]: copy(source,stage/'LICENSES'/name)
    (stage/'SOURCE.md').write_text('对应源码：https://github.com/GrassBl0ck/CaotaiCup/tree/'+args.version+'/mc\n本包 source/ 同时保留全部收录源码及第三方原许可。授权范围见 source/LICENSING.md。公开玩法 AGPL-3.0-only，平台框架和接口 MPL-2.0，通用工具 GPL-3.0-only。历史二进制与第三方组件保留原许可。\n',encoding='utf-8')
    provenance={'java':25,'paperApi':'26.3','experimentalDefaultEnabled':False,'sourceFiles':len(selected),'cushionJarSha256':digest(cushion.read_bytes()),'realtimeJarSha256':digest(realtime.read_bytes()),'combatJarSha256':digest(combat.read_bytes()),'probeJarSha256':digest(probe.read_bytes()),'spiritSkyJarSha256':digest(spirit.read_bytes()),'spiritSkyMapTemplate':json.loads((MC/'spirit-sky/map-template.json').read_text(encoding='utf-8')),'ocmBuild':'Complete reference source and Gradle build entry; no bundled shaded OCM binary'}
    provenance['sourceCommit'] = subprocess.check_output(
        ['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()
    provenance['legacy'] = {"paperApi": "26.3"}
    if current:
        provenance['legacy'].update(
            paperBuild=223, ocmCompileOnlyVersion="2.8.0", ocmCompileOnlySha256=file_hash(args.ocm_jar),
            rebuilt=["CushionWarsProbe", "CushionWarsRealtime", "CaorenSpiritSky",
                     "CrossEraCombat", "CrossEraProbe"])
    elif args.legacy_bundle:
        provenance['legacy'].update(release="v2.7.2", sha256=LEGACY_HASH)
        if args.paper_libraries:
            provenance['legacy'].update(reused=["CrossEraCombat", "CrossEraProbe"],
                                        rebuilt=["CushionWarsProbe", "CushionWarsRealtime", "CaorenSpiritSky"])
    else:
        provenance['legacy']['source'] = 'local builds'
    if network:
        provenance.pop('paperApi')
        provenance['network'] = stage_network(MC, work, stage, args, validate_plugin=validate_plugin,
                                              pack_datapack=pack_datapack, copy=copy,
                                              combat=combat if current else None)
        if checked_source_commit(ROOT) != initial_commit or provenance['sourceCommit'] != initial_commit:
            raise ValueError('MC source commit changed during packaging')
    write_bundle(stage,output,args.version,provenance)
    print(json.dumps({'path':str(output),'sha256':digest(output.read_bytes()),'sourceFiles':len(selected),'experimentalDefaultEnabled':False},ensure_ascii=False))

if __name__=='__main__': main()
