"""Exercise ordinary UnrealSharp startup, game selection and upstream hot reload."""
import argparse,csv,hashlib,json,os,signal,socket,subprocess,time,urllib.request
from pathlib import Path

parser=argparse.ArgumentParser()
parser.add_argument('--editor',type=Path,required=True)
parser.add_argument('--game',choices=['pal3','pal3a'],default='pal3')
parser.add_argument('--data-path',type=Path)
parser.add_argument('--output',type=Path)
parser.add_argument('--check-hot-reload',action='store_true')
parser.add_argument('--require-hot-patch',action='store_true',help='Require an in-place method update in both probe projects')
args=parser.parse_args()
if args.require_hot_patch:args.check_hot_reload=True
root=Path(__file__).resolve().parents[1]
out=(args.output or root/'Saved/Review'/('OrdinaryEditor-'+args.game+'-'+time.strftime('%Y%m%d-%H%M%S'))).resolve();out.mkdir(parents=True,exist_ok=True)
log=out/'Editor.log';log.unlink(missing_ok=True)
result_path=out/'Result.json';result_path.unlink(missing_ok=True)
with socket.socket() as listener:listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
env=os.environ.copy()
if args.data_path:env[args.game.upper()+'_DATA_PATH']=str(args.data_path.resolve())
command_line=[str(args.editor.resolve()),str(root/'SharpDemo.uproject'),'-UserDir='+str(out/'User'),'-unattended','-nosplash','-nosound','-ini:RemoteControl:[/Script/RemoteControlCommon.RemoteControlSettings]:RemoteControlHttpServerPort='+str(port),'-ExecCmds=WebControl.StartServer','-abslog='+str(log)]
if os.name == 'nt':command_line += ['-dx12','-sm6']
if args.require_hot_patch:command_line.append('-DotNetInterp')
probe=root/'Script/PluginRegression/ReloadProbe.cs';original=probe.read_bytes();source_changed=False
frontend=root/'Script/Pal3.Frontend/APal3Driver.cs';frontend_original=frontend.read_bytes();frontend_changed=False
frontend_dll = root / 'Binaries/Managed/net10.0/Pal3.Frontend.dll'
def frontend_hash(): return hashlib.sha256(frontend_dll.read_bytes()).hexdigest()

stream=(out/'stdout.log').open('w')
try:process=subprocess.Popen(command_line,cwd=root,env=env,stdout=stream,stderr=subprocess.STDOUT,start_new_session=os.name!='nt')
except BaseException:stream.close();raise
peak=0;host=None;native='/Script/SharpDemo.Default__Pal3DebugOverlay'

def text():return log.read_text(errors='replace') if log.exists() else ''
def call(path,function,parameters=None):
    request=urllib.request.Request(f'http://127.0.0.1:{port}/remote/object/call',data=json.dumps({'objectPath':path,'functionName':function,'parameters':parameters or {}}).encode(),headers={'Content-Type':'application/json'},method='PUT')
    with urllib.request.urlopen(request,timeout=20) as response:return json.load(response)
def sample():
    global peak
    if os.name == 'nt':
        tasklist_args = ['tasklist', '/FI', f'PID eq {process.pid}', '/FO', 'CSV', '/NH']
        output = subprocess.run(tasklist_args, capture_output=True, text=True).stdout
        row = next(csv.reader(output.splitlines()), [])
        if len(row) < 5 or row[1] != str(process.pid):
            return
        rss = int(''.join(character for character in row[4] if character.isdecimal()))
        cpu = None
    else:
        ps_args = ['ps', '-p', str(process.pid), '-o', 'rss=,%cpu=']
        data = subprocess.run(ps_args, capture_output=True, text=True).stdout.split()
        if len(data) < 2:
            return
        rss, cpu = int(data[0]), float(data[1])
    peak = max(peak, rss)
    with (out / 'memory.jsonl').open('a') as log_file:
        log_file.write(json.dumps({'time': time.time(), 'rssKiB': rss, 'cpu': cpu}) + '\n')
    if peak > 12 * 1024 * 1024:
        raise RuntimeError('Editor exceeded 12 GiB RSS guard')
def wait(condition,label,seconds=180):
    end=time.monotonic()+seconds;last=''
    while time.monotonic()<end:
        sample()
        if process.poll() is not None:raise RuntimeError('Editor exited during '+label)
        if 'Fatal error:' in text():raise RuntimeError('Fatal during '+label)
        try:
            value=condition()
            if value:return value
        except (OSError,ValueError,KeyError) as error:last=str(error)
        time.sleep(1)
    raise TimeoutError(label+': '+last)
def command(name,argument=''):
    value=json.loads(call(host,'ExecuteGameCommand',{'command':name,'argument':argument})['ReturnValue'])
    if name!='host-status' and not value.get('ok'):raise RuntimeError(str(value))
    return value

def completed_updates():
    log_text=text()
    return log_text.count('C# Hot Reload completed') + log_text.count('C# hot patch done')

def probe_revisions():
    return [call('/Script/UnrealSharp.Default__'+name+'_C','GetRevision')['ReturnValue'] for name in ['ReloadProbe','SecondReloadProbe']]
result=None
patched_probes=[]
try:
    try:
        print('START',args.game,process.pid,flush=True)
        ready_message = 'C# Hot Reload is ready' if args.check_hot_reload else 'Engine is initialized.'
        wait(lambda:ready_message in text(),'editor initialization',240)
        saved=wait(lambda:call('/Script/SharpDemo.Default__ProjectFileLibrary','GetSavedDirectory')['ReturnValue'],'HTTP and native API',90)
        assert Path(saved).resolve().is_relative_to((out/'User').resolve()),saved
        if args.check_hot_reload:
            assert wait(probe_revisions,'ordinary reflected probes')==['revision-1','revision-1']
            completed=completed_updates()
            probe.write_bytes(original.replace(b'revision-1',b'revision-2'));source_changed=True
            wait(lambda:completed_updates()>completed,'source-save hot reload')
            wait(lambda:probe_revisions()==['revision-2','revision-2'],'both projects rebound')
            completed=completed_updates()
            restore_start=len(text())
            probe.write_bytes(original);source_changed=False
            wait(lambda:completed_updates()>completed,'restore hot reload')
            wait(lambda:probe_revisions()==['revision-1','revision-1'],'restored functions')
            probes=['PluginRegression','PluginRegression.Second']
            def patched():
                restored_log=text()[restore_start:]
                return [name for name in probes if f'Patched {name} in place,' in restored_log]
            if args.require_hot_patch:
                # RC can observe the new methods before the log writer flushes both messages.
                wait(lambda:patched()==probes,'in-place patch for both probe projects',15)
            patched_probes=patched()
            print('PASS hot reload in both projects. Patched in place:',patched_probes,flush=True)
            previous_hash=frontend_hash()
            frontend_completed=completed_updates()
            marker=b'BeginPlay - starting managed runtime smoke probe'
            assert marker in frontend_original
            frontend.write_bytes(frontend_original.replace(marker,marker+b' [ordinary-hot-reload]'));frontend_changed=True
            wait(lambda:frontend_hash()!=previous_hash,'shared PAL3 frontend recompiled')
            wait(lambda:completed_updates()>frontend_completed,'shared frontend reload completed')
            print('PASS actual PAL3/PAL3A frontend recompilation',flush=True)

        assert 'An explicit assembly set is active' not in text()
        assert 'Full boot starting' not in text(),'Loading code unexpectedly started a game'
        call(native,'StartPieSession')
        def find_host():
            paths=call(native,'FindActorPaths',{'NameContains':'GameHostDriver','MaxCount':2})['ReturnValue']
            return next((p.split(' |')[0] for p in paths.splitlines() if 'PersistentLevel' in p),None)
        host=wait(find_host,'game host')
        assert not command('host-status')['running']
        menu=wait(lambda:command('host-ui')['result'] if command('host-ui')['result']['visible'] else None,'menu')
        expected_games = ['pal3', 'pal3a', 'pal4', 'pal5', 'pal5q']
        game_ids = {game['id'] for game in menu['games']}
        assert set(expected_games) <= game_ids, menu
        for game in expected_games:
            command('host-click','host_game:'+game);assert not command('host-status')['running']
        command('host-click','host_game:'+args.game);command('host-click','host_start')
        def title():
            state=command('status')['result']
            if state.get('bootError') or state.get('sceneLoadError'):raise RuntimeError(str(state))
            return state if state.get('state')=='Title' and not state.get('loadingScene') else None
        state=wait(title,'game title',240)
        expected=('q01','yn09a') if args.game=='pal3' else ('q02','qn08y')
        assert (state['city'].lower(),state['scene'].lower())==expected,state
        if args.check_hot_reload:assert '[ordinary-hot-reload]' in text(),'Game actor did not execute the new frontend body'
        (out/'title.json').write_text(json.dumps(state,ensure_ascii=False,indent=2))
        for i in range(3):command('gc');time.sleep(1);sample();assert command('status')['result']['state']=='Title'
        command('scene','1')
        def gameplay():
            state=command('status')['result']
            if state.get('sceneLoadError'):raise RuntimeError(str(state))
            return state if state.get('state')=='Gameplay' and not state.get('loadingScene') and state.get('playerHasControl') else None
        scene=wait(gameplay,'first debug scene')
        assert scene['team'] == (['JingTian'] if args.game=='pal3' else ['NanGongHuang']), scene
        assert len(command('slots')['result'])==100
        assert len(command('list')['result']['scenes'])==(4 if args.game=='pal3' else 3)
        command('save','99');command('load','99');loaded=wait(gameplay,'save reload')
        for i in range(3):command('gc');time.sleep(1);sample()
        result={'game':args.game,'passed':True,'hotReload':args.check_hot_reload,'patchedProbes':patched_probes,'peakRssKiB':peak,'title':expected,'scene':scene,'loaded':loaded,'log':str(log)}

    finally:
        try:
            if source_changed:probe.write_bytes(original)
        finally:
            if frontend_changed:
                if process.poll() is None:
                    try:call(native,'StopPieSession');time.sleep(2)
                    except Exception:pass
                try:previous_hash=frontend_hash()
                finally:frontend.write_bytes(frontend_original)
                if process.poll() is None:
                    wait(lambda:frontend_hash()!=previous_hash,'restore shared frontend')

finally:
    try:
        if process.poll() is None:
            try:call(native,'StopPieSession');call(native,'ExecConsoleCommand',{'Command':'QUIT_EDITOR'})
            except Exception:pass
            try:process.wait(timeout=25)
            except subprocess.TimeoutExpired:
                if os.name == 'nt':
                    process.terminate()
                else:
                    os.killpg(process.pid,signal.SIGTERM)
                try:process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    if os.name == 'nt':
                        process.kill()
                    else:
                        os.killpg(process.pid,signal.SIGKILL)
                    process.wait()

    finally:
        stream.close()

if result is not None:
    result_path.write_text(json.dumps(result,ensure_ascii=False,indent=2))
    print('PASS',args.game,'peak RSS',round(peak/1024),'MiB',flush=True)
