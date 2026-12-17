"""Small, dependency-free local stdio client for the Studio film examples.

Use only with a trusted installation, workspace, scripts and assets. Studio runs C#
and Blender builders with the local user's rights when trusted=True.
"""
import base64
import hashlib
import json
from pathlib import Path
import subprocess


def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


class Studio:
    def __init__(self, dll, workspace, log, *, trusted=False):
        self.log = Path(log).resolve()
        self.log.mkdir(parents=True, exist_ok=False)
        self.workspace = Path(workspace).resolve()
        self.workspace.mkdir(parents=True, exist_ok=True)
        args = ['dotnet', str(Path(dll).resolve()), '--mcp-config', '--workspace', str(self.workspace)]
        cfg = json.loads(subprocess.check_output(args + (['--allow-code'] if trusted else [])))
        cfg = cfg['mcpServers']['duxel']
        self.revision = None
        self.project = None
        self.serial = 0
        self.stderr = (self.log / 'stderr.log').open('wb')
        self.proc = subprocess.Popen([cfg['command'], *cfg['args']], stdin=subprocess.PIPE,
                                     stdout=subprocess.PIPE, stderr=self.stderr)

    def __enter__(self):
        try:
            info = self.rpc('initialize', dict(protocolVersion='2025-06-18', capabilities={},
                                               clientInfo=dict(name='DuxelFilmClient', version='1.0')))
            self.save('server', info)
            self.rpc('notifications/initialized', notify=True)
            self.tools = {t['name'] for t in self.rpc('tools/list')['tools']}
            self.save('tools', sorted(self.tools))
            return self
        except BaseException:
            self.close()
            raise

    def close(self):
        self.proc.stdin.close()
        try:
            self.proc.wait(timeout=15)
        except subprocess.TimeoutExpired:
            self.proc.terminate()
            self.proc.wait()
        finally:
            self.stderr.close()
            self.proc.stdout.close()

    def __exit__(self, kind, value, trace):
        self.close()
        if not kind and self.proc.returncode:
            raise RuntimeError(f'Studio exited with {self.proc.returncode}.')

    def save(self, name, data):
        with (self.log / (name+'.json')).open('x', encoding='utf-8') as out:
            json.dump(data, out, indent=2, ensure_ascii=False)

    def rpc(self, method, params=None, notify=False):
        message = dict(jsonrpc='2.0', method=method, params=params or {})
        if not notify:
            self.serial += 1
            message['id'] = self.serial
        if method == 'tools/call' and params['name'] in ('film_blender', 'film_render'):
            params['_meta'] = {'progressToken':str(self.serial)}
        self.proc.stdin.write((json.dumps(message, separators=(',',':'), ensure_ascii=False)+'\n').encode())
        self.proc.stdin.flush()
        if notify:
            return
        previous = 0
        while True:
            line = self.proc.stdout.readline()
            if not line:
                raise RuntimeError(f'Studio closed the connection. See {self.log}/stderr.log')
            reply = json.loads(line)
            if reply.get('method') == 'notifications/progress':
                p = reply['params']
                if str(p['progressToken']) != str(self.serial) or not previous < p['progress'] <= p['total']:
                    raise RuntimeError('Unexpected progress notification.')
                previous = p['progress']
                with (self.log/'progress.jsonl').open('a', encoding='utf-8') as f:
                    f.write(json.dumps(dict(request=self.serial, **p))+'\n')
                if previous == 1 or previous % 30 == 0 or previous == p['total']:
                    print('frames', previous, p['total'], flush=True)
            elif reply.get('id') == self.serial:
                if 'error' in reply:
                    raise RuntimeError(str(reply['error'])[:1000])
                return reply['result']

    def call(self, tool, *, expect_error=False, **args):
        if tool not in self.tools:
            raise ValueError(f'Tool not exposed: {tool}')
        if tool not in ('game_workspace','game_reference'):
            args.setdefault('project',self.project)
            if tool not in ('game_read','film_create'):
                args.setdefault('revision',self.revision)
        print('request', self.serial+1, tool, self.project, flush=True)
        reply = self.rpc('tools/call',dict(name=tool, arguments=args))
        save = f'{self.serial:04}-{tool}'
        data = reply.get('structuredContent')
        if data is None:
            raise RuntimeError(str(reply.get('content'))[:1200])
        if data != json.loads(reply['content'][0]['text']):
            raise RuntimeError('MCP text and structured response disagree.')
        self.save(save, data)
        if bool(reply.get('isError')) != expect_error:
            raise RuntimeError(f'{tool} unexpected result: {str(data)[:2000]}')
        if expect_error:
            print('expected error',str(data)[:190],flush=True)
            return data
        self.revision = data.get('revision',self.revision)
        if data.get('imagePath'):
            still = Path(data['imagePath'])
            block = reply['content'][1]
            if (block['type'],block['mimeType']) != ('image','image/png') or base64.b64decode(block['data']) != still.read_bytes():
                raise RuntimeError('MCP still and disk image differ.')
        for key in ['movie','subtitle']:
            if data.get(key+'Path') and digest(data[key+'Path']).lower() != data[key+'Sha256'].lower():
                raise RuntimeError(f'{key} integrity check failed.')
        print('received',save,data.get('runId',data.get('plateKey','')), str(self.revision)[:12],flush=True)
        return data

    def open(self, project, *, create=False, starter="blank"):
        self.project, self.revision = project, None
        if create:
            return self.call('film_create',starter=starter)
        return self.call('game_read')

    def edit(self, files):
        edits = []
        for name, value in files.items():
            if isinstance(value,Path):
                value = (value.read_text(encoding='utf-8-sig') if name.lower().endswith('.cs')
                         else value.read_bytes())
            field = {'base64':base64.b64encode(value).decode('ascii')} if isinstance(value,bytes) else {'text':value}
            edits.append(dict(path='Film/'+name, **field))
        return self.call('game_edit',edits=edits)
