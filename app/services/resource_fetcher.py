import json
import time
import os
from pathlib import Path
from typing import Any


RESOURCES_FILE = Path(__file__).parent.parent.parent / "data" / "resources.json"
CACHE_DIR = Path(__file__).parent.parent.parent / "data" / "cache"
CACHE_TTL = 86400  # 24 小时


def _load_resources() -> dict:
    if RESOURCES_FILE.exists():
        with open(RESOURCES_FILE, encoding="utf-8") as f:
            return json.load(f)
    return {"platforms": [], "exam_papers": [], "subject_links": {}}


def get_platforms(subject: str | None = None) -> list[dict[str, Any]]:
    data = _load_resources()
    platforms = data.get("platforms", [])
    if subject:
        platforms = [
            p for p in platforms
            if "全科" in p.get("subjects", []) or subject in p.get("subjects", [])
        ]
    return platforms


def get_subject_links(subject: str, grade: int) -> list[dict[str, Any]]:
    data = _load_resources()
    links = data.get("subject_links", {}).get(subject, [])
    return [l for l in links if grade in l.get("grades", [grade])]


def get_exam_papers() -> list[dict[str, Any]]:
    data = _load_resources()
    return data.get("exam_papers", [])


def get_all_resources(subject: str | None = None, grade: int | None = None) -> dict[str, Any]:
    return {
        "platforms": get_platforms(subject),
        "subject_links": get_subject_links(subject, grade) if subject and grade else [],
        "exam_papers": get_exam_papers(),
    }
