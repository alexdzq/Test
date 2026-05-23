from pydantic import BaseModel
from datetime import datetime
from typing import Any


class StudentCreate(BaseModel):
    name: str
    grade: int


class StudentOut(BaseModel):
    id: int
    name: str
    grade: int
    avatar_color: str
    created_at: datetime
    last_active_at: datetime

    class Config:
        from_attributes = True


class PracticeStartRequest(BaseModel):
    student_id: int
    subject: str
    grade: int
    chapter: str | None = None
    session_type: str = "chapter"
    difficulty: int | None = None


class AnswerSubmit(BaseModel):
    session_id: int
    question_id: str
    student_answer: str
    time_spent_secs: int = 0


class AnswerResult(BaseModel):
    is_correct: bool
    correct_answer: str
    answer_detail: str
    next_question: dict[str, Any] | None
    session_complete: bool = False


class TutorChatRequest(BaseModel):
    student_id: int
    subject: str
    question_id: str | None = None
    question_content: str | None = None
    message: str
    conversation_id: int | None = None


class WrongAnswerNoteUpdate(BaseModel):
    student_note: str


class ProgressSummary(BaseModel):
    subject: str
    total_done: int
    correct_rate: float
    streak_days: int
    wrong_count: int
