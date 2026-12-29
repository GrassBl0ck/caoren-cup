# SPDX-License-Identifier: GPL-3.0-only
"""Discover default CS command names, including registrations made in loops."""
import re


# Only these shared names have an explicit pre-dispatch owner. A third owner
# (or two declarations from the same owner) must still fail the inventory.
SHARED = {
    **{name: {"core", "bridge"} for name in
       ("css_pause", "css_p", "css_tech", "css_tac", "css_unpause", "css_up")},
    "css_god": {"admin", "bridge"},
    "css_last": {"admin", "bridge"},
}


# The names for these calls come from the catalogs and config declarations below.
# A new loop must declare its source instead of silently contributing zero entries.
DYNAMIC_ARGUMENTS = {
    "cs/admin-plugin/CS2-SimpleAdmin/Commands/RegisterCommands.cs": {"name", "alias"},
    "cs/game-plugin/PluginSplit/CaorenCupCore/CaorenCupCoreCommands.cs": {'$"css_{mode}"'},
    "cs/duel-plugin/CaorenDuelPlugin.cs": {'"css_" + alias'},
    "cs/game-plugin/PluginSplit/CaorenCupCore/CaorenCupCorePauseCommands.cs": {"name"},
    "cs/game-plugin/PluginSplit/CaorenCupInGameMenu/InGameMenuFeature.cs": {"name", "legacyName"},
    "cs/game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints/PluginRuntime.cs": {'$"css_{alias}"'},
    "cs/web-bridge/CaorenCupPlugin/AbilityMatchIntegration.cs": {"commandName"},
    "cs/web-bridge/CaorenCupPlugin/CaorenCupPlugin.cs": {
        "AbilitySyncProtocol.AckCommandName", "AbilityRuntimeProtocol.ReadyCommandName"
    },
}


def aliases_in(body):
    if not body.strip():
        return
    for value in body.strip().removesuffix(",").split(","):
        match = re.fullmatch(r'\s*"([\w-]+)"\s*', value)
        if not match:
            raise ValueError(f"未识别的命令别名: {value[:80]}")
        yield match[1]


def command_names(path, text):
    # Keep quoted URLs intact when dropping disabled registrations.
    text = re.sub(r'''"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])'|//[^\n]*|/\*[\s\S]*?\*/''',
                  lambda m: " " if m[0].startswith("/") else m[0], text)
    pending = set(DYNAMIC_ARGUMENTS.get(path, ()))
    for call in re.finditer(r'\b(AddCommand|ConsoleCommand|AddMenuCommand)\s*\(\s*', text):
        tail = text[call.end():call.end() + 512]
        if call[1] == "AddMenuCommand":
            if tail.startswith("string name, string legacyName,"):
                continue
            pair = re.match(r'"([\w-]+)"\s*,\s*"([\w-]+)"\s*,', tail)
            if not pair:
                raise ValueError(f"未识别菜单命令: {path} {tail[:80]}")
            yield from pair.groups()
            continue
        first = re.match(r'([^,)]+)[,)]', tail)
        arg = first[1].strip() if first else ""
        literal = re.fullmatch(r'"([^"\\]+)"', arg)
        if literal:
            yield literal[1]
        elif call[1] == "AddCommand" and arg in pending:
            pending.remove(arg)
        elif call[1] == "AddCommand" and (suffix := re.fullmatch(r'\$"\{prefix\}([\w-]+)"', arg)):
            loop = re.search(r'foreach\s*\(\s*var\s+prefix\s+in\s+new\[\]\s*\{([^}]+)\}\s*\)\s*\{'
                             r'(?:[^{}]|\{prefix\})*$', text[:call.start()])
            if not loop:
                raise ValueError(f"未识别命令前缀来源: {path} {arg}")
            for part in loop[1].strip().removesuffix(",").split(","):
                prefix = re.fullmatch(r'"([\w-]*)"|string\.Empty', part.strip())
                if not prefix:
                    raise ValueError(f"未识别命令前缀: {path} {part}")
                yield (prefix[1] or "") + suffix[1]
        else:
            raise ValueError(f"未登记的动态命令: {path} {tail[:80]}")
    if pending:
        raise ValueError(f"未找到已登记的动态命令调用: {path} {sorted(pending)}")

    if path.endswith("/RegisterCommands.cs"):
        # Commands.json entries without a callback are not registered.
        callbacks = set(re.findall(r'new\(\s*"(css_\w+)"', text))
        for key, aliases in re.findall(
            r'"(css_\w+)"\s*,\s*new Command\s*\{\s*Aliases\s*=\s*\[([^\]]*)\]', text
        ):
            names = list(aliases_in(aliases))
            if key in callbacks:
                yield from names
            elif key == "css_resize" and "css_size" in names and "Modules.Start(" in text:
                # The current resize handler lives in FunCommands; SimpleAdmin
                # also attaches its legacy default alias at module startup.
                yield "css_size"
    elif path.endswith("/CS2-SimpleAdmin_FunCommands/Config.cs"):
        for group in re.findall(r'List<string>\s+\w+Commands\s*\{[^}]*\}\s*=\s*\[([^\]]*)\]', text):
            for name in aliases_in(group):
                # FunCommands delegates targeted noclip to the command owned by Core.
                if name != "css_noclip":
                    yield name
    elif path.endswith(("/CaorenDuelPlugin.cs", "/SkinCommandCatalog.cs")):
        field = "DuelWeaponAliases" if path.endswith("/CaorenDuelPlugin.cs") else "PlayerCommands"
        group = re.search(rf"\b{field}\s*=\s*new[^{{;]*\{{([^}}]*)\}}\s*;", text)
        if not group:
            raise ValueError(f"未识别命令字典: {path} {field}")
        for row in group[1].strip().removesuffix(",").split(","):
            match = re.match(r'\s*\[\s*"([\w-]+)"\s*\]\s*=', row)
            if not match:
                raise ValueError(f"未识别命令字典键: {path} {row[:80]}")
            yield "css_" + match[1]
    elif path.endswith("/AbilityMatchIntegration.cs"):
        group = re.search(r'MatchCompatibilityCommandNames\s*\{[^}]*\}\s*=\s*\[([^\]]+)\]', text)
        if not group:
            raise ValueError("未识别桥接兼容命令表")
        yield from aliases_in(group[1])
    elif path.endswith(("/AbilitySyncProtocol.cs", "/AbilityRuntimeProtocol.cs")):
        yield from re.findall(r'const string (?:Ack|Ready)CommandName\s*=\s*"(css_\w+)"', text)
    elif path.endswith(("/PluginHelpCatalog.cs", "/CaorenCupCorePauseCommands.cs")):
        for group in re.findall(r'(?:PauseCommands|ModeCommandIds[^=]*)\s*=\s*\[([^\]]+)\]', text):
            for cmd in aliases_in(group):
                yield cmd if cmd.startswith("css_") else "css_" + cmd


def register(owners, command, owner, path):
    key = command.lower()
    previous = owners.setdefault(key, {})
    if previous and (owner in previous or set(previous) | {owner} != SHARED.get(key)):
        raise ValueError(f"指令冲突: {command} ({', '.join(previous.values())}, {path})")
    previous[owner] = path
