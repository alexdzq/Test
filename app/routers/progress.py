from fastapi import APIRouter, Depends, HTTPException
from sqlalchemy import func
from sqlalchemy.orm import Session
from datetime import datetime, timedelta

from app.database import get_db
from app.models import Student, PracticeSession, StudentAnswer, WrongAnswer

router = APIRouter(prefix="/api/progress", tags=["progress"])


@router.get("/{student_id}/summary")
def get_summary(student_id: int, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    sessions = db.query(PracticeSession).filter(
        PracticeSession.student_id == student_id,
        PracticeSession.completed_at.isnot(None),
    ).all()

    by_subject: dict[str, dict] = {}
    for s in sessions:
        sub = s.subject
        if sub not in by_subject:
            by_subject[sub] = {"total": 0, "correct": 0, "sessions": 0}
        by_subject[sub]["total"] += s.total
        by_subject[sub]["correct"] += s.correct
        by_subject[sub]["sessions"] += 1

    result = []
    for sub, stats in by_subject.items():
        rate = stats["correct"] / stats["total"] if stats["total"] else 0
        result.append({
            "subject": sub,
            "total_done": stats["total"],
            "correct_rate": round(rate * 100, 1),
            "sessions": stats["sessions"],
        })

    return {"student_id": student_id, "subjects": result}


@router.get("/{student_id}/calendar")
def get_calendar(student_id: int, days: int = 30, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    since = datetime.utcnow() - timedelta(days=days)
    sessions = db.query(PracticeSession).filter(
        PracticeSession.student_id == student_id,
        PracticeSession.started_at >= since,
    ).all()

    daily: dict[str, int] = {}
    for s in sessions:
        day = s.started_at.strftime("%Y-%m-%d")
        daily[day] = daily.get(day, 0) + s.total

    return {"calendar": daily}


@router.get("/{student_id}/wrong-stats")
def get_wrong_stats(student_id: int, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    wrongs = db.query(WrongAnswer).filter(
        WrongAnswer.student_id == student_id,
        WrongAnswer.mastered == False,
    ).all()

    by_subject: dict[str, int] = {}
    for w in wrongs:
        by_subject[w.subject] = by_subject.get(w.subject, 0) + 1

    return {"wrong_by_subject": by_subject, "total_wrong": len(wrongs)}


@router.get("/{student_id}/streak")
def get_streak(student_id: int, db: Session = Depends(get_db)):
    sessions = db.query(PracticeSession).filter(
        PracticeSession.student_id == student_id,
    ).order_by(PracticeSession.started_at.desc()).all()

    if not sessions:
        return {"streak_days": 0}

    study_days = sorted(
        {s.started_at.date() for s in sessions}, reverse=True
    )

    streak = 1
    today = datetime.utcnow().date()
    if study_days[0] < today - timedelta(days=1):
        return {"streak_days": 0}

    for i in range(1, len(study_days)):
        if (study_days[i - 1] - study_days[i]).days == 1:
            streak += 1
        else:
            break

    return {"streak_days": streak}
