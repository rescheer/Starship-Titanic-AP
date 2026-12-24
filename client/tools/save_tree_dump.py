"""Reads a Starship Titanic save and prints its object tree, one object per line, in the same format as
SaveTree.Dump in the client. The client's tests use it as an independent check on SaveTree: both read the same
file and their dumps must match.

Usage: python save_tree_dump.py <file>

The file may be gzip (a save), zlib (newgame.st) or already decompressed. Each line is
"depth|class|name|parent|unused4|visible|pending|dest|roomflags", with "-" for a field the object doesn't have, and the last line is
"state|" and the eleven numbers CGameManager::save writes first.

This parser is written separately from SaveTree on purpose: it splits the file into lines and follows the markers,
where SaveTree scans characters. Keep it that way, so a bug in one isn't copied into the other.
"""
import gzip
import re
import sys
import zlib

TREE_START = '\n{\n\t"CProjectItem"'
QUOTED = re.compile(r'^\t*"((?:[^"\\]|\\.)*)" $')
NUMBER = re.compile(r'^\t*(-?\d+) $')
FLOAT = re.compile(r'^\t*-?\d+\.\d{6} $')
RESOURCE_KEY = '"Resource Key..." '


def read_text(path):
    with open(path, 'rb') as f:
        data = f.read()
    if data[:2] == b'\x1f\x8b':
        data = gzip.decompress(data)
    elif data[:1] == b'\x78':
        data = zlib.decompress(data)
    return data.decode('latin-1')


def split_blocks(lines, start):
    """Yields (first line, last line) of each top-level block, and returns the index after the tree."""
    i = start
    while i < len(lines):
        if lines[i] != '{':
            return i
        depth = 0
        j = i
        while True:
            # Strings can't hold a raw newline, and escape their braces, so a line that is only a brace is one.
            stripped = lines[j].strip('\t')
            if stripped == '{':
                depth += 1
            elif stripped == '}':
                depth -= 1
                if depth == 0:
                    break
            j += 1
        yield i, j
        # Blocks are "\n{ ... }\n", so one empty line sits between two of them. The game state follows the last
        # block's "}\n" directly.
        i = j + 1
        if i + 1 < len(lines) and lines[i] == '' and lines[i + 1] == '{':
            i += 1
    return i


def unquote(line):
    match = QUOTED.match(line)
    return match and match.group(1)


def game_object_fields(body):
    """(unused4, visible, pending, dest, roomflags) for a CGameObject, found by the shape CGameObject::save writes before its resource key."""
    keys = [i for i, line in enumerate(body) if line.strip('\t') == RESOURCE_KEY]
    if not keys:
        return None
    k = keys[-1]
    if k < 12 or not all(FLOAT.match(body[k - n]) for n in (10, 11, 12)) \
            or not all(NUMBER.match(body[k - n]) for n in range(1, 10)):
        return None
    unused4, visible, pending, dest, room_flags = (int(NUMBER.match(body[k - n]).group(1)) for n in (6, 5, 4, 3, 2))
    # The room flags are unsigned, but written with %d.
    return unused4, visible, pending, dest % 2**32, room_flags % 2**32


def main():
    text = read_text(sys.argv[1])
    start = text.index(TREE_START) + 1
    lines = text[start:].split('\n')

    stack = []      # names of the open parents
    last = None     # name of the last object read
    depth = 0
    out = []
    blocks = split_blocks(lines, 0)
    end = None
    while True:
        try:
            first, final = next(blocks)
        except StopIteration as stop:
            end = stop.value
            break
        body = lines[first + 1:final]
        label = unquote(body[0])
        if len(body) == 1 and label in ('DOWN', 'UP', 'ALONG'):
            if label == 'DOWN':
                stack.append(last)
                depth += 1
            elif label == 'UP':
                stack.pop()
                depth -= 1
            continue
        name = unquote(body[-4]) if len(body) >= 5 else None
        fields = game_object_fields(body)
        fields = fields if fields else ('-',) * 5
        parent = stack[-1] if stack and stack[-1] is not None else '-'
        out.append('|'.join([str(depth), label, name if name is not None else '-', parent] + [str(f) for f in fields]))
        last = name

    tail = '\n'.join(lines[end:]).split()
    out.append('state|' + ' '.join(tail[:11]))
    sys.stdout.write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
