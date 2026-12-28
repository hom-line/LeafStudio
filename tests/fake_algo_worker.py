# -*- coding: utf-8 -*-
"""Python stand-in for algo/algo_worker.py (AlgoHost contract tests T9-T12 only).

Same framing and --root rule as the real service; answers ping / version, and misbehaves on purpose when
FAKE_ALGO_MODE says so:
  badversion  every reply has version 3
  badid       every reply after the first (the version handshake) has the wrong id
  hang-once   the first ping after start-up never answers, as long as the file FAKE_MARKER does not exist
              (the fake creates it), so a restarted service answers
  big         ping answers with a frame header announcing 25 MiB
  crash       ping exits the process
Every command received is appended to <root>/received_commands.log.
"""
import json, os, struct, sys, time
import zlib

args = sys.argv[1:]
root = args[args.index('--root') + 1]
if not os.path.isdir(root) or os.listdir(root):
    sys.exit(2)
mode = os.environ.get('FAKE_ALGO_MODE', '')
marker = os.environ.get('FAKE_MARKER', '')
log = open(os.devnull if '--real-protocol' in args else os.path.join(root, 'received_commands.log'),
           'a', encoding='utf-8')
stdin, stdout = sys.stdin.buffer, sys.stdout.buffer
answered = 0
profile = args[args.index('--profile') + 1] if '--profile' in args else None
bg = profile == 'bg'
gates = args[args.index('--bg-gates') + 1] if '--bg-gates' in args else None
bg_validate = '--bg-validate' in args
real_protocol = '--real-protocol' in args


def read(n):
    data = b''
    while len(data) < n:
        chunk = stdin.read(n - len(data))
        if not chunk:
            return None
        data += chunk
    return data


def send(obj):
    body = json.dumps(obj).encode('utf-8')
    stdout.write(struct.pack('<i', len(body)) + body)
    stdout.flush()


def fake_bg(req, reply):
    def wait(name):
        if gates:
            path = os.path.join(gates, name)
            while not os.path.isfile(path):
                time.sleep(.02)

    wait('load')
    if gates:
        with open(os.path.join(gates, 'pid'), 'w', encoding='ascii') as f:
            f.write(str(os.getpid()))
    send({'version': 2, 'id': reply['id'], 'status': 'PROGRESS', 'stage': 'inference'})
    wait('finish')
    with open(os.path.join(root, req['Image']), 'rb') as f:
        w, h = struct.unpack('>II', f.read(24)[16:24])

    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))

    row = b'\x00' + bytes(w // 2) + bytes([255]) * (w - w // 2)
    with open(os.path.join(root, req['Output']), 'xb') as f:
        f.write(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 0, 0, 0, 0))
                + chunk(b'IDAT', zlib.compress(row * h)) + chunk(b'IEND', b''))
    reply.update(width=w, height=h)
    send(reply)


def validate_bg(req, reply):
    image, mask = req.get('Image', ''), req.get('Output', '')
    if not isinstance(image, str) or not isinstance(mask, str) or any(
            part == '..' for name in (image, mask) for part in name.replace('\\', '/').split('/')):
        code = 'PATH_NOT_ALLOWED'
    else:
        with open(os.path.join(root, image), 'rb') as source:
            width, height = struct.unpack('>II', source.read(24)[16:24])
        code = 'IMAGE_PIXEL_LIMIT' if width > 8000 or height > 8000 or width * height > 100_000_000 else 'OK'
    reply.update(status='ERROR', code=code)
    send(reply)


while True:
    head = read(4)
    if head is None:
        break
    req = json.loads(read(struct.unpack('<i', head)[0]).decode('utf-8'))
    cmd = req.get('Command')
    log.write(str(cmd) + '\n'); log.flush()
    reply = {'version': 2, 'id': req.get('Id'), 'status': 'OK', 'code': 'OK'}
    if cmd == 'version':
        reply.update(worker='algo', protocol=2, python='fake', commands=['ping', 'version'])
        if bg:
            reply.update(profile='bg', commands=['ping', 'version', 'bg-remove'])
        elif profile == 'handwriting':
            reply.update(profile='handwriting', commands=['ping', 'version', 'handwriting',
                'handwriting-remember', 'handwriting-memory', 'handwriting-font', 'handwriting-capture'])
        elif real_protocol:
            reply.update(commands=['ping', 'version', 'ocr', 'enhance', 'image-load', 'ocr-region', 'formula-propose'])
    elif bg and cmd == 'bg-remove':
        if bg_validate:
            validate_bg(req, reply)
        else:
            fake_bg(req, reply)
        break
    elif cmd == 'ping':
        if mode == 'crash':
            os._exit(71)
        if mode == 'big':
            stdout.write(struct.pack('<i', 25 * 1024 * 1024)); stdout.flush()
            time.sleep(30)
        if mode == 'hang-once' and marker and not os.path.exists(marker):
            open(marker, 'w').close()
            time.sleep(3600)
        reply['pong'] = True
    else:
        reply.update(status='ERROR', code='COMMAND_NOT_ALLOWED')
    if mode == 'badversion':
        reply['version'] = 3
    if mode == 'badid' and answered > 0:
        reply['id'] = -1
    answered += 1
    send(reply)
