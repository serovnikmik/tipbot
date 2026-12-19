#!/usr/bin/env python3
"""Deterministic native Streamer.bot response/guard schema shared by build and patch."""
from __future__ import annotations

import uuid

NAMESPACE = uuid.UUID("bd28352d-b7e4-4b4a-b4a0-3ae095c7d998")
RESPONSE_ACTIONS = {"TipBot Chat Message"}
# Historical one-off patch fixtures intentionally retain the pre-2.0.26 layout.
LEGACY_RESPONSE_ACTIONS = {
    "TipBot Tip Command", "TipBot Balance Command", "TipBot Admin Grant",
    "TipBot Block Tips", "TipBot Unblock Tips",
}


def fixed_id(kind: str, name: str) -> str:
    return str(uuid.uuid5(NAMESPACE, kind + ":" + name))


def native_chat_response(action_name: str) -> dict:
    """Confirmed live DonationAlerts Twitch Send Message schema, with safe bot routing."""
    return {
        "text": "%tipBotResponse%",
        "pin": False,
        "pinToStreamEnd": False,
        "useBot": True,
        "fallback": False,
        "id": fixed_id("chat-response", action_name),
        "weight": 0.0,
        "type": 10,
        "parentId": None,
        "enabled": True,
        "index": 2,
    }


def native_response_guard(action_name: str) -> dict:
    """Break before Send Message when the response argument is null or empty.

    Documented Core/Logic If-Else (type 120), Is Null or Empty (operation 9),
    True-group Break (type 124), matching Streamer.bot's native export schema.
    """
    true_group_id = fixed_id("response-true-group", action_name)
    return {
        "input": "%tipBotResponse%",
        "operation": 9,
        "value": None,
        "autoType": False,
        "subActions": [
            {
                "random": False,
                "subActions": [{
                    "id": fixed_id("response-break", action_name),
                    "weight": 0.0,
                    "type": 124,
                    "parentId": true_group_id,
                    "enabled": True,
                    "index": 0,
                }],
                "id": true_group_id,
                "weight": 0.0,
                "type": 99901,
                "parentId": None,
                "enabled": True,
                "index": 0,
            },
            {
                "random": False,
                "subActions": [],
                "id": fixed_id("response-false-group", action_name),
                "weight": 0.0,
                "type": 99902,
                "parentId": None,
                "enabled": True,
                "index": 1,
            },
        ],
        "id": fixed_id("response-if", action_name),
        "weight": 0.0,
        "type": 120,
        "parentId": None,
        "enabled": True,
        "index": 1,
    }
