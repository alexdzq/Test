import json
import random
from pathlib import Path
from typing import Any


DATA_DIR = Path(__file__).parent.parent.parent / "data" / "questions"

_questions_cache: dict[str, list[dict]] = {}
_curriculum_cache: dict | None = None


def _load_all() -> None:
    global _questions_cache
    if _questions_cache:
        return
    for json_file in DATA_DIR.glob("*.json"):
        with open(json_file, encoding="utf-8") as f:
            data = json.load(f)
        key = json_file.stem  # e.g. "math_7"
        _questions_cache[key] = data.get("questions", [])


def load_curriculum() -> dict:
    global _curriculum_cache
    if _curriculum_cache:
        return _curriculum_cache
    curriculum_path = DATA_DIR.parent / "curriculum.json"
    if curriculum_path.exists():
        with open(curriculum_path, encoding="utf-8") as f:
            _curriculum_cache = json.load(f)
    else:
        _curriculum_cache = {}
    return _curriculum_cache


def get_questions(
    subject: str,
    grade: int,
    chapter: str | None = None,
    difficulty: int | None = None,
    exclude_ids: set[str] | None = None,
    limit: int = 10,
) -> list[dict[str, Any]]:
    _load_all()
    key = f"{subject}_{grade}"
    questions = _questions_cache.get(key, [])

    if chapter:
        questions = [q for q in questions if q.get("chapter") == chapter]
    if difficulty:
        questions = [q for q in questions if q.get("difficulty") == difficulty]
    if exclude_ids:
        questions = [q for q in questions if q["id"] not in exclude_ids]

    random.shuffle(questions)
    return questions[:limit]


def get_question_by_id(question_id: str) -> dict[str, Any] | None:
    _load_all()
    for questions in _questions_cache.values():
        for q in questions:
            if q["id"] == question_id:
                return q
    return None


def get_chapters(subject: str, grade: int) -> list[str]:
    _load_all()
    key = f"{subject}_{grade}"
    questions = _questions_cache.get(key, [])
    seen: dict[str, int] = {}
    for q in questions:
        ch = q.get("chapter", "")
        if ch:
            seen[ch] = seen.get(ch, 0) + 1
    return list(seen.keys())


def get_adaptive_difficulty(correct_count: int, total_count: int) -> int:
    if total_count < 5:
        return 1
    rate = correct_count / total_count
    if rate >= 0.80:
        return 3
    elif rate >= 0.60:
        return 2
    return 1


def get_wrong_book_questions(question_ids: list[str]) -> list[dict[str, Any]]:
    return [q for qid in question_ids if (q := get_question_by_id(qid))]


SUBJECT_MAP = {
    "math": "数学",
    "chinese": "语文",
    "english": "英语",
    "physics": "物理",
    "chemistry": "化学",
    "biology": "生物",
    "history": "历史",
    "geography": "地理",
    "moral": "道德与法治",
}

SUBJECT_ICON = {
    "math": "📐",
    "chinese": "📖",
    "english": "🔤",
    "physics": "⚡",
    "chemistry": "🧪",
    "biology": "🌿",
    "history": "🏛️",
    "geography": "🌍",
    "moral": "🏫",
}

SUBJECT_COLOR = {
    "math": "#4F46E5",
    "chinese": "#DC2626",
    "english": "#059669",
    "physics": "#D97706",
    "chemistry": "#7C3AED",
    "biology": "#16A34A",
    "history": "#B45309",
    "geography": "#0284C7",
    "moral": "#64748B",
}

GRADE_SUBJECTS = {
    7: ["math", "chinese", "english", "biology", "history", "geography", "moral"],
    8: ["math", "chinese", "english", "physics", "biology", "history", "geography", "moral"],
    9: ["math", "chinese", "english", "physics", "chemistry", "history", "moral"],
}
