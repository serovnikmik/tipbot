#!/usr/bin/env python3
"""Shared static checks for the central adapter's reflection-only load boundary."""
from __future__ import annotations

import re

_LITERAL_OR_COMMENT = re.compile(
    r'@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\''
    r'|//[^\r\n]*|/\*.*?\*/',
    re.DOTALL,
)
FORBIDDEN_TYPES = (
    "TipBotEngine", "TipBotSettings", "TipBotConfiguration", "ChatMessageRequest",
    "EnsureUserRequest", "TipRequest", "DonationRequest", "OutboxClaimRequest",
    "OutboxClaimResult", "OutboxItem", "OutboxOperationResult", "BackupResult",
    "BalanceResult", "TipResult", "TipOutcome", "ChatResult", "DonationResult",
    "AdminGrantRequest", "AdminGrantResult", "AdminGrantOutcome",
    "UserTipBlockRequest", "UserTipBlockResult", "UserTipBlockOutcome",
    "ExtensionTipCommand", "ExtensionTipResult", "ExtensionBridge",
    "SQLiteConnection", "SQLiteCommand", "SQLiteParameter", "SQLiteTransaction",
)


def code_only(source: str) -> str:
    """Blank literals/comments so reflection type-name strings remain legal."""
    return _LITERAL_OR_COMMENT.sub(lambda match: " " * len(match.group(0)), source)


def validate_central_isolation(source: str) -> None:
    code = code_only(source)
    forbidden_patterns = [
        r"\busing\s+(?:static\s+)?TipBot\b",
        r"\busing\s+(?:static\s+)?System\.Data\.SQLite\b",
        r"\bTipBot\s*\.",
        r"\bSystem\.Data\.SQLite\b",
        r"\bdynamic\b",
        r"\btypeof\s*\(\s*TipBot\b",
    ] + [r"\b" + re.escape(name) + r"\b" for name in FORBIDDEN_TYPES]
    for pattern in forbidden_patterns:
        if re.search(pattern, code):
            raise ValueError("Central adapter contains a forbidden compile-time dependency: " + pattern)

    for required in (
        "private static object _engine;",
        "private static Type _engineType;",
        'private static readonly string ManagedSqlitePath = Path.Combine(RuntimeRoot, "bin", "System.Data.SQLite.dll");',
        'private static readonly string TipBotAssemblyPath = Path.Combine(RuntimeRoot, "bin", "TipBot.dll");',
        'private static readonly string NativeSqlitePath = Path.Combine(RuntimeRoot, "bin", "e_sqlite3.dll");',
        "LoadLibrary(NativeSqlitePath)",
        'Assembly.LoadFrom(ManagedSqlitePath)',
        'Assembly.LoadFrom(TipBotAssemblyPath)',
    ):
        if required not in source:
            raise ValueError("Central adapter load/cache contract missing: " + required)

    try:
        loader = source.split("private static Type GetEngineType()", 1)[1].split(
            "private static object GetEngine()", 1)[0]
    except IndexError as exc:
        raise ValueError("Central adapter explicit loader methods are missing") from exc
    ordered = (
        "EnsureNativeSqliteLoaded()",
        "Assembly.LoadFrom(ManagedSqlitePath)",
        "Assembly.LoadFrom(TipBotAssemblyPath)",
        'GetType("TipBot.TipBotEngine", true)',
    )
    positions = [loader.find(item) for item in ordered]
    if -1 in positions or positions != sorted(positions):
        raise ValueError("Central loader must load native SQLite, managed SQLite, then TipBot")
    if loader.count("Assembly.LoadFrom(") != 2 or source.count("Assembly.LoadFrom(") != 2:
        raise ValueError("Only the central adapter may explicitly load exactly SQLite then TipBot")


def validate_minimal_wrapper(source: str, method: str) -> None:
    expected = 'CPH.ExecuteMethod("TipBot Method Collection", "' + method + '")'
    if (source.count("CPH.ExecuteMethod(") != 1 or expected + ";" not in source
            or "return CPH.ExecuteMethod" in source or source.count("return true;") != 1):
        raise ValueError("Wrapper must dispatch once and then return true: " + method)
    if "Assembly.LoadFrom(" in source or "using System.Reflection" in source:
        raise ValueError("Wrapper must not own assembly loading: " + method)
    code = code_only(source)
    if re.search(r"\bTipBot\s*\.|\bSystem\.Data\.SQLite\b|\bTipBotEngine\b", code):
        raise ValueError("Wrapper contains a compile-time TipBot/SQLite dependency: " + method)
