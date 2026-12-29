# SPDX-License-Identifier: GPL-3.0-only
"""Static inventory of the registration forms used by the command center.

Do not run server.ts or read a local account store. Unsupported expressions
must be surfaced for review instead of silently dropping their routes.
"""
import re


ROUTE = re.compile(r"\b(?:app|router)\s*\.\s*(get|post|patch|put|delete|head|options|all)\s*\(\s*")
SOCKET = re.compile(r"\bsocket\s*\.\s*(?:on|once)\s*\(\s*")
LITERAL = re.compile(r"""(['"])([^'"\r\n]*)\1""")
ARRAY = re.compile(r"\[([^\[\]]*)\]")
CONSTANT = re.compile(r"\bconst\s+(\w+)\s*=\s*(['\"])([^'\"]*)\2\s*;")
FOR_VALUES = re.compile(r"for\s*\(\s*const\s+(\w+)\s+of\s+\[([^\]]*)\](?:\s+as const)?\s*\)")


def string_list(body):
    values = []
    for part in body.strip().rstrip(",").split(","):
        match = LITERAL.fullmatch(part.strip())
        if not match:
            raise ValueError(f"无法解析入口列表：{body[:100]}")
        values.append(match[2])
    return values


def path_values(expression, names):
    literal = LITERAL.fullmatch(expression)
    if literal:
        return [literal[2]]
    if expression in names:
        if names[expression] is None:
            raise ValueError(f"路由变量有多个定义：{expression}")
        return names[expression]
    array = ARRAY.fullmatch(expression)
    if array:
        return [value for part in array[1].strip().rstrip(",").split(",")
                for value in path_values(part.strip().removeprefix("..."), names)]
    template = re.fullmatch(r"\x60([^$\x60]*)\$\{(\w+)\}([^$\x60]*)\x60", expression)
    if template and template[2] in names:
        return [template[1] + value + template[3] for value in path_values(template[2], names)]
    suffix = re.fullmatch(r"""(\w+)\s*\+\s*(['"])([^'"]+)\2""", expression)
    if suffix and suffix[1] in names:
        return [value + suffix[3] for value in path_values(suffix[1], names)]
    if re.fullmatch(r"/\^.+\$/[i]?", expression):
        return [expression]
    raise ValueError(f"未识别的路由：{expression[:100]}")


def http_entries(text):
    names = {}

    def define(name, values):
        # Same local name in multiple scopes is ambiguous to a file-level scan.
        names[name] = None if name in names else values

    for match in CONSTANT.finditer(text):
        define(match[1], [match[3]])
    for loop in FOR_VALUES.finditer(text):
        if LITERAL.match(loop[2].strip()):
            define(loop[1], string_list(loop[2]))
    # The portal expands each board into a short URL and its HTML alias.
    for name, body, mapped in re.findall(
        r"const\s+(\w+)\s*=\s*\[([^\[\]]*)\](\.flatMap\([^;\n]*\))?\s*;", text
    ):
        if not LITERAL.match(body.strip()):
            continue
        if mapped and not re.fullmatch(
            r"""\.flatMap\((\w+)\s*=>\s*\['/'\s*\+\s*\1,\s*'/'\s*\+\s*\1\s*\+\s*'\.html'\]\)""", mapped
        ):
            continue
        if mapped:
            define(name, ["/" + item + ext for item in string_list(body) for ext in ("", ".html")])
        elif all(LITERAL.fullmatch(item.strip()) for item in body.split(",")):
            define(name, string_list(body))
    for call in ROUTE.finditer(text):
        tail = text[call.end():]
        if tail.startswith("/^"):
            end = re.match(r"/\^.*?\$/i?\s*,", tail)
        elif tail.startswith("["):
            end = re.match(r"\[[^\]]*\]\s*,", tail)
        else:
            end = re.match(r"[^,\n]*,", tail)
        if not end:
            raise ValueError(f"请核对路由声明：{tail[:80]}")
        for name in path_values(end[0][:-1].strip(), names):
            if not name.startswith("/"):
                raise ValueError(f"路由不是绝对路径：{name}")
            yield f"{call[1]}:{name}"


def socket_entries(text, events):
    constants = {}
    for match in CONSTANT.finditer(text):
        constants[match[1]] = None if match[1] in constants else match[3]
    for call in SOCKET.finditer(text):
        expr = text[call.end():].partition(",")[0].strip()
        literal = LITERAL.fullmatch(expr)
        if literal:
            yield "socket:" + literal[2]
        elif expr in constants and constants[expr] is not None:
            yield "socket:" + constants[expr]
        elif expr.startswith("WsEvents.") and expr[9:] in events:
            yield "socket:" + events[expr[9:]]
        elif expr == "WsEvents[action]":
            actions = re.search(r"const abilityActions:[^=]+=\s*\[([^\]]+)\]", text)
            if not actions:
                raise ValueError("找不到异能事件列表")
            for action in string_list(actions[1]):
                yield "socket:" + events[action]
        else:
            raise ValueError(f"未识别的 Socket 事件：{expr[:80]}")


JS_STRING_OR_COMMENT = re.compile(r""""(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|\x60(?:\\.|[^\x60\\])*\x60|//[^\n]*|/\*[\s\S]*?\*/""")


def entries(path, text, events):
    # Ignore commented-out declarations, not URL delimiters in string literals.
    text = JS_STRING_OR_COMMENT.sub(lambda m: " " if m[0].startswith("/") else m[0], text)
    unsupported = re.search(r"\b(?:app|router)\s*(?:\.\s*route\s*\(|\[[^\]]+\]\s*\()", text)
    if unsupported:
        raise ValueError(f"未识别的路由注册：{unsupported[0]}")
    if ROUTE.search(text):
        yield from http_entries(text)
    if SOCKET.search(text):
        yield from socket_entries(text, events)
    if path.endswith("/records/query.ts"):
        for name in re.findall(r"""q\.action\s*[!=]==\s*['"](\w[\w-]*)['"]""", text):
            yield "query:" + name
        for body in re.findall(r"\[([^\[\]]+)\]\.includes\(q\.action\)", text):
            for name in string_list(body):
                yield "query:" + name
