"""S6.34 (H7 A): tries Leaf Studio's bridge for Leaf Chat by hand, and shows how a client talks to it.

Only Python's standard library. The pairing key stays in memory: it is neither written nor printed. It changes no note:
it can only write drafts, proposals and artifacts, extract text, and ask to export and organize files, where Leaf Studio allows it. Windows only.

    py -3.12 tools\\leaf_bridge_try.py            asks for the 6-digit code, then for commands
    py -3.12 tools\\leaf_bridge_try.py --pipe X   when more than one Leaf Studio is open

Commands: projects | list | search <words> | read <n> | open <n> | page <key> | context | use <n> | cloud | local |
draft <title>: <text> | propose <n> <text> (replaces the first block of a note) | undo (the last thing made) |
save <file name>: <text> (.md .txt .csv .json .html .svg) | extract <n> [first-last] (a PDF source; with pages: OCR) |
task | cancel (the last extraction) |
files [<n>] (writable folders, or what is in one) | newdir <n> <name> | rename <n> <new name> | move <n> <n of a folder> |
export <n of a note> <n of a folder in files> (each waits until the person agrees in Leaf Studio) |
upload <path> [name] (a .png, .jpg or .pdf of this computer, sent in pieces and saved as an artifact) |
skills | skill <n> (the project's Skills, read only) |
translate <n> (a PDF or picture source into 4 翻譯; the person translates) | tstatus (4's progress) |
workdir (waits until the person presses 在終端機開啟 in Leaf Studio and shows the folder; Ctrl+C stops waiting) |
again (connects anew with the key) | quit.  <n> is the number in the last list.
"""
import argparse
import base64
import hashlib
import hmac
import json
import os
import sys
import uuid

PREFIX = 'leaf-studio.bridge.'
CLIENT = {'name': 'leaf-desktop', 'version': '0.0.0-try', 'hostKind': 'webview'}


class Bridge:
    def __init__(self, pipe):
        self.pipe = pipe
        self.file = None
        self.next_id = 0
        self.pairing = self.key = self.last = None
        self.ended = {}

    def connect(self):
        self.close()
        self.file = open('\\\\.\\pipe\\' + self.pipe, 'r+b', buffering=0)
        hello = {'protocol': 'leaf.bridge/1', 'client': CLIENT}
        if self.pairing is None:
            return self.call('bridge.hello', hello)
        hello['pairingId'] = self.pairing
        challenge = self.call('bridge.hello', hello).get('challenge')
        if challenge is None:
            raise RuntimeError('Leaf Studio does not know this pairing any more')
        hello['proof'] = base64.b64encode(hmac.new(self.key, challenge.encode(), hashlib.sha256).digest()).decode()
        return self.call('bridge.hello', hello)

    def close(self):
        if self.file is not None:
            self.file.close()
            self.file = None

    def line(self):
        data = b''
        while not data.endswith(b'\n'):
            part = self.file.read(65536)
            if not part:
                raise ConnectionError('Leaf Studio closed the connection')
            data += part
        return data

    def call(self, method, params):
        """One request at a time. Events that come in between are shown."""
        self.next_id += 1
        request = {'jsonrpc': '2.0', 'id': self.next_id, 'method': method, 'params': params}
        self.file.write(json.dumps(request, ensure_ascii=False).encode() + b'\n')
        while True:
            for raw in self.line().splitlines():
                message = json.loads(raw)
                if message.get('id') == self.next_id and 'result' in message:
                    return message['result']
                if 'error' in message:
                    raise RuntimeError(message['error']['message'])
                if message['method'] == 'event.action.completed':
                    self.ended[message['params'].get('invocationId')] = message['params']
                print('  event:', message['method'], json.dumps(message['params'], ensure_ascii=False)[:120])

    def wait(self, name):
        """S6.40: the next event of this name; the others that come before it are shown."""
        while True:
            for raw in self.line().splitlines():
                message = json.loads(raw)
                if message.get('method') == name:
                    return message['params']
                print('  event:', message.get('method'), json.dumps(message.get('params'), ensure_ascii=False)[:120], flush=True)

    def invoke(self, action, given, project=None, cloud=False):
        invocation = str(uuid.uuid4())
        params = {'actionId': action, 'invocationId': invocation, 'input': given,
                  'origin': {'conversationId': 'try', 'messageId': 'try', 'modelId': 'leaf_bridge_try',
                             'modelLocation': 'cloud' if cloud else 'local', 'userInitiated': True}}
        if project is not None:
            params['projectId'] = project
        result = self.call('action.invoke', params)
        if result['status'] == 'awaiting_confirmation':
            print('  請在 Leaf Studio 同意或不同意…', flush=True)
            while invocation not in self.ended:
                for raw in self.line().splitlines():
                    message = json.loads(raw)
                    print('  event:', message['method'], json.dumps(message['params'], ensure_ascii=False)[:120], flush=True)
                    if message['method'] == 'event.action.completed':
                        self.ended[message['params'].get('invocationId')] = message['params']
            result = self.call('action.invoke', params)     # the same invocationId: the answer, nothing is done again
        if result['status'] != 'succeeded':
            raise RuntimeError(result['status'] + ': ' + result['error']['code'])
        if result.get('undo', {}).get('available'):
            self.last = invocation
        return result['output']


def choose_pipe(wanted):
    if wanted:
        return wanted
    found = [p for p in os.listdir('\\\\.\\pipe\\') if p.startswith(PREFIX)]
    if len(found) == 1:
        return found[0]
    sys.exit('Leaf Chat 對接沒有打開。請在 Leaf Studio 的設定頁打開。' if not found
             else '有好幾個 Leaf Studio，請用 --pipe 選一個：\n' + '\n'.join(found))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--pipe')
    bridge = Bridge(choose_pipe(parser.parse_args().pipe))
    try:
        bridge.connect()
        code = input('Leaf Studio 顯示的 6 位數代碼：').replace(' ', '')
        print('請在 Leaf Studio 按「允許」…')
        pair = bridge.call('bridge.pair', {'code': code, 'client': CLIENT})
    except (OSError, RuntimeError) as e:
        sys.exit('沒有配對成功：%s' % e)
    bridge.pairing, bridge.key = pair['pairingId'], base64.b64decode(pair['key'])
    print('已配對。指令：projects、use 1、list、search 字、read 1、open 1、page home、context、draft 標題: 內容、propose 1 新的文字、undo、save a.md: 內容、upload 圖.png、skills、skill 1、translate 1、tstatus、extract 1、extract 1 1-2、task、cancel、files、files 1、newdir 1 新資料夾、rename 2 新名稱.txt、move 2 1、export 筆記號碼 資料夾號碼、cloud、local、again、quit')
    kinds = {'md': 'text/markdown', 'txt': 'text/plain', 'csv': 'text/csv', 'json': 'application/json', 'html': 'text/html', 'svg': 'image/svg+xml'}
    projects, items, project, cloud, run, files, skills = [], [], None, False, None, [], []
    while True:
        try:
            command, _, rest = input('> ').strip().partition(' ')
        except EOFError:
            return
        try:
            if command == 'quit':
                return
            elif command in ('cloud', 'local'):
                cloud = command == 'cloud'
            elif command == 'again':
                print('  paired:', bridge.connect()['paired'])
            elif command == 'workdir':
                print('  請在 Leaf Studio 的專案頁「檔案」按「在終端機開啟」…', flush=True)
                offered = bridge.wait('event.workdir.offered')
                print('  資料夾：', offered['path'], '（' + offered['access'] + '）')
            elif command == 'context':
                print(json.dumps(bridge.invoke('studio.context.get', {}, cloud=cloud), ensure_ascii=False, indent=1))
            elif command == 'projects':
                projects = bridge.invoke('project.list', {}, cloud=cloud)['projects']
                for i, p in enumerate(projects, 1):
                    print('  %d  %s' % (i, p['name']))
                print('  共 %d 個' % len(projects))
            elif command == 'use':
                project = projects[int(rest) - 1]['id']
            elif command == 'page':
                bridge.invoke('view.open', {'page': rest}, cloud=cloud)
            elif command in ('list', 'search', 'read', 'open', 'draft', 'propose', 'save', 'upload', 'skills', 'skill', 'translate', 'tstatus', 'extract', 'task', 'cancel', 'files', 'newdir', 'rename', 'move', 'export') and project is None:
                print('  先用 projects 和 use 選專案')
            elif command == 'draft':
                title, _, text = rest.partition(':')
                print('  草稿：', bridge.invoke('note.create_draft', {'title': title.strip(), 'markdown': text.strip()}, project, cloud)['noteId'])
            elif command == 'propose':
                number, _, text = rest.partition(' ')
                note = items[int(number) - 1]['id']
                now = bridge.invoke('note.read', {'noteId': note, 'format': 'blocks'}, project, cloud)
                edit = {'op': 'replace', 'blockId': json.loads(now['content'])['blocks'][0]['block_id'], 'markdown': text}
                made = bridge.invoke('note.propose', {'noteId': note, 'baseRevision': now['revision'], 'edits': [edit]}, project, cloud)
                print('  提案：', made['proposalId'])
            elif command == 'save':
                name, _, text = rest.partition(':')
                kind = kinds.get(name.strip().rpartition('.')[2].lower(), 'text/plain')
                print('  成果：', bridge.invoke('artifact.save', {'fileName': name.strip(), 'mediaType': kind, 'text': text.strip()}, project, cloud)['artifactId'])
            elif command == 'upload':
                # S6.38 (U2 A): in pieces of at most 1 MiB, then the artifact
                path, _, name = rest.strip().strip('"').partition('" ') if rest.strip().startswith('"') else rest.strip().partition(' ')
                with open(path, 'rb') as f:
                    content = f.read()
                name = (name.strip() or os.path.basename(path))
                kind = {'png': 'image/png', 'jpg': 'image/jpeg', 'jpeg': 'image/jpeg', 'pdf': 'application/pdf'}.get(name.rpartition('.')[2].lower(), '')
                begun = bridge.call('upload.begin', {'projectId': project, 'mediaType': kind, 'size': len(content), 'sha256': hashlib.sha256(content).hexdigest()})
                step = begun['chunkBytes']
                for at in range(0, len(content), step):
                    bridge.call('upload.chunk', {'uploadId': begun['uploadId'], 'offset': at, 'data': base64.b64encode(content[at:at + step]).decode('ascii')})
                print('  ' + json.dumps(bridge.call('upload.commit', {'uploadId': begun['uploadId']}), ensure_ascii=False))
                print('  成果：', bridge.invoke('artifact.save', {'fileName': name, 'mediaType': kind, 'uploadId': begun['uploadId']}, project, cloud)['artifactId'])
            elif command == 'skills':
                skills = bridge.invoke('skill.list', {}, project, cloud)['skills']
                for n, s in enumerate(skills, 1):
                    print('  %d. %s  %s%s' % (n, s['name'], s['description'], '' if s['readable'] else '（讀不到：' + s['why'] + '）'))
            elif command == 'skill':
                s = skills[int(rest) - 1]
                print(bridge.invoke('skill.read', {'rootId': s['rootId'], 'skill': s['folder']}, project, cloud)['text'])
            elif command == 'translate':
                got = bridge.invoke('translate.prepare', {'sourceId': items[int(rest) - 1]['id']}, project, cloud)
                print('  ④ 開了：%d 頁，翻成 %s，引擎 %s（要你在 Leaf Studio 按翻譯）' % (got['pages'], got['targetLang'], got['engine']))
            elif command == 'tstatus':
                now = bridge.invoke('translate.status', {}, project, cloud)
                print('  %s' % ('④ 沒有 Leaf Chat 開的東西' if not now['open'] else '%d 頁  %d/%d 段  %s  %s' % (
                    now['pages'], now['done'], now['total'], '翻譯中' if now['translating'] else '停著', now['targetLang'])))
            elif command == 'extract':
                number, _, pages = rest.partition(' ')
                given = {'sourceId': items[int(number) - 1]['id']}
                if pages:
                    first, _, last = pages.partition('-')
                    given.update(mode='ocr', firstPage=int(first), lastPage=int(last or first))
                run = bridge.invoke('extract.start', given, project, cloud)['runId']
                print('  擷取：', run)
            elif command in ('task', 'cancel'):
                if run is None:
                    print('  還沒有擷取')
                else:
                    now = bridge.invoke('task.get' if command == 'task' else 'task.cancel', {'id': run, 'kind': 'run'}, project, cloud)
                    print('  %s  %d/%d' % (now['state'], now['done'], now['total']))
            elif command == 'files':
                given = {'kinds': ['file'], 'limit': 100}
                if rest:
                    at = files[int(rest) - 1]
                    given.update(rootId=at['id'], folder=at.get('relativePath', ''))
                files = bridge.invoke('project.content.list', given, project, cloud)['items']
                for i, f in enumerate(files, 1):
                    print('  %d  %s  %s' % (i, '資料夾' if f.get('folder') else f.get('length'), f['name']))
            elif command in ('newdir', 'rename', 'move'):
                number, _, value = rest.partition(' ')
                at = files[int(number) - 1]
                path = at.get('relativePath', '')
                op = {'op': {'newdir': 'create_folder'}.get(command, command), 'rootId': at['id'], 'path': path}
                if command == 'newdir':
                    op['path'] = (path + '/' if path else '') + value
                else:
                    op.update(expectedLength=at['length'], expectedModified=at['modified'])
                if command == 'rename':
                    op['newName'] = value
                elif command == 'move':
                    to = files[int(value) - 1]
                    op.update(targetRootId=to['id'], targetFolder=to.get('relativePath', ''))
                print('  ' + json.dumps(bridge.invoke('file.organize', {'operations': [op]}, project, cloud), ensure_ascii=False))
            elif command == 'export':
                note, _, to = rest.partition(' ')
                at = files[int(to) - 1]
                given = {'noteId': items[int(note) - 1]['id'], 'format': 'markdown', 'rootId': at['id']}
                print('  ' + json.dumps(bridge.invoke('note.export', given, project, cloud), ensure_ascii=False))
            elif command == 'undo':
                if bridge.last is None:
                    print('  沒有可以收回的')
                else:
                    result = bridge.call('action.undo', {'invocationId': bridge.last})
                    print('  ' + result['status'], result.get('error', {}).get('code', ''))
            elif command == 'list':
                items = bridge.invoke('project.content.list', {'limit': 50}, project, cloud)['items']
                for i, item in enumerate(items, 1):
                    print('  %d  %s  %s' % (i, item['kind'], item['name']))
            elif command == 'search':
                found = bridge.invoke('search.query', {'query': rest}, project, cloud)
                items = [h['item'] for h in found['hits']]
                for i, h in enumerate(found['hits'], 1):
                    print('  %d  %s  %s  %s' % (i, h['item']['kind'], h['item']['name'], h['snippet']))
                print('  共 %d 筆' % found['total'])
            elif command == 'read':
                item = items[int(rest) - 1]
                if item['kind'] == 'note':
                    print(bridge.invoke('note.read', {'noteId': item['id']}, project, cloud)['content'])
                else:
                    print(bridge.invoke('content.read_text', {'item': item}, project, cloud)['text'])
            elif command == 'open':
                bridge.invoke('view.open', {'page': 'projects', 'projectId': project, 'item': items[int(rest) - 1]}, cloud=cloud)
            elif command:
                print('  沒有這個指令')
        except (ValueError, IndexError):
            print('  沒有這個號碼')
        except (OSError, RuntimeError) as e:
            print('  ' + str(e))


if __name__ == '__main__':
    main()
