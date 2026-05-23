import json
from datetime import datetime, timedelta
from fastapi import APIRouter, Depends, HTTPException
from sqlalchemy.orm import Session

from app.database import get_db
from app.models import Student, PracticeSession, StudentAnswer, WrongAnswer
from app.schemas import PracticeStartRequest, AnswerSubmit, AnswerResult
from app.services import question_bank as qb

router = APIRouter(prefix="/api/practice", tags=["practice"])

SM2_INTERVALS = [1, 3, 7, 14, 21]


def _next_review_at(review_count: int) -> datetime:
    days = SM2_INTERVALS[min(review_count, len(SM2_INTERVALS) - 1)]
    return datetime.utcnow() + timedelta(days=days)


@router.post("/start")
def start_session(data: PracticeStartRequest, db: Session = Depends(get_db)):
    student = db.get(Student, data.student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    difficulty = data.difficulty or qb.get_adaptive_difficulty(0, 0)
    questions = qb.get_questions(
        subject=data.subject,
        grade=data.grade,
        chapter=data.chapter,
        difficulty=difficulty,
        limit=10,
    )
    if not questions:
        raise HTTPException(status_code=404, detail="该章节暂无题目")

    session = PracticeSession(
        student_id=data.student_id,
        subject=data.subject,
        grade=data.grade,
        chapter=data.chapter,
        session_type=data.session_type,
        total=len(questions),
    )
    db.add(session)
    db.commit()
    db.refresh(session)

    question_ids = [q["id"] for q in questions]
    return {
        "session_id": session.id,
        "total": len(questions),
        "question_ids": question_ids,
        "first_question": _format_question(questions[0], 0, len(questions)),
    }


@router.post("/{session_id}/answer", response_model=AnswerResult)
def submit_answer(session_id: int, data: AnswerSubmit, db: Session = Depends(get_db)):
    session = db.get(PracticeSession, session_id)
    if not session:
        raise HTTPException(status_code=404, detail="会话不存在")

    question = qb.get_question_by_id(data.question_id)
    if not question:
        raise HTTPException(status_code=404, detail="题目不存在")

    is_correct = _check_answer(question, data.student_answer)

    answer_record = StudentAnswer(
        session_id=session_id,
        question_id=data.question_id,
        student_answer=data.student_answer,
        is_correct=is_correct,
        time_spent_secs=data.time_spent_secs,
    )
    db.add(answer_record)

    if is_correct:
        session.correct += 1
    else:
        _upsert_wrong_answer(db, session, question)

    answered_count = db.query(StudentAnswer).filter(StudentAnswer.session_id == session_id).count() + 1
    session_complete = answered_count >= session.total
    if session_complete:
        session.completed_at = datetime.utcnow()

    db.commit()

    next_question = None
    if not session_complete:
        answered_ids = {a.question_id for a in session.answers}
        answered_ids.add(data.question_id)
        candidates = qb.get_questions(
            subject=session.subject,
            grade=session.grade,
            chapter=session.chapter,
            exclude_ids=answered_ids,
            limit=1,
        )
        if candidates:
            next_question = _format_question(candidates[0], answered_count, session.total)

    return AnswerResult(
        is_correct=is_correct,
        correct_answer=question.get("answer", ""),
        answer_detail=question.get("answer_detail", ""),
        next_question=next_question,
        session_complete=session_complete or next_question is None,
    )


@router.get("/{session_id}/result")
def get_result(session_id: int, db: Session = Depends(get_db)):
    session = db.get(PracticeSession, session_id)
    if not session:
        raise HTTPException(status_code=404, detail="会话不存在")
    answered = db.query(StudentAnswer).filter(StudentAnswer.session_id == session_id).count()
    rate = session.correct / answered if answered else 0
    duration = None
    if session.completed_at:
        duration = int((session.completed_at - session.started_at).total_seconds())
    return {
        "session_id": session_id,
        "subject": session.subject,
        "chapter": session.chapter,
        "total": answered,
        "correct": session.correct,
        "correct_rate": round(rate * 100, 1),
        "duration_secs": duration,
    }


def _check_answer(question: dict, student_answer: str) -> bool:
    correct = str(question.get("answer", "")).strip().upper()
    student = student_answer.strip().upper()
    if question.get("type") == "single_choice":
        return student == correct
    return student == correct


def _format_question(q: dict, index: int, total: int) -> dict:
    return {
        "id": q["id"],
        "index": index,
        "total": total,
        "type": q.get("type"),
        "difficulty": q.get("difficulty", 1),
        "content": q.get("content", ""),
        "options": q.get("options"),
        "chapter": q.get("chapter", ""),
        "knowledge_tags": q.get("knowledge_tags", []),
    }


def _upsert_wrong_answer(db: Session, session: PracticeSession, question: dict):
    existing = (
        db.query(WrongAnswer)
        .filter(
            WrongAnswer.student_id == session.student_id,
            WrongAnswer.question_id == question["id"],
        )
        .first()
    )
    if existing:
        existing.wrong_count += 1
        existing.last_wrong_at = datetime.utcnow()
        existing.next_review_at = _next_review_at(existing.review_count)
        existing.mastered = False
    else:
        wrong = WrongAnswer(
            student_id=session.student_id,
            question_id=question["id"],
            subject=session.subject,
            grade=session.grade,
            next_review_at=_next_review_at(0),
        )
        db.add(wrong)
