import json
from datetime import datetime, timedelta
from fastapi import APIRouter, Depends, HTTPException
from sqlalchemy.orm import Session

from app.database import get_db
from app.models import Student, WrongAnswer
from app.schemas import WrongAnswerNoteUpdate
from app.services.question_bank import get_question_by_id

router = APIRouter(prefix="/api/wrong-book", tags=["wrong-book"])

SM2_INTERVALS = [1, 3, 7, 14, 21]


@router.get("/{student_id}")
def list_wrong_answers(
    student_id: int,
    subject: str | None = None,
    mastered: bool = False,
    due_only: bool = False,
    page: int = 1,
    per_page: int = 20,
    db: Session = Depends(get_db),
):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    query = db.query(WrongAnswer).filter(WrongAnswer.student_id == student_id)
    query = query.filter(WrongAnswer.mastered == mastered)
    if subject:
        query = query.filter(WrongAnswer.subject == subject)
    if due_only:
        query = query.filter(WrongAnswer.next_review_at <= datetime.utcnow())

    total = query.count()
    entries = query.order_by(WrongAnswer.next_review_at.asc()).offset((page - 1) * per_page).limit(per_page).all()

    items = []
    for entry in entries:
        question = get_question_by_id(entry.question_id)
        items.append({
            "id": entry.id,
            "question_id": entry.question_id,
            "subject": entry.subject,
            "grade": entry.grade,
            "wrong_count": entry.wrong_count,
            "review_count": entry.review_count,
            "last_wrong_at": entry.last_wrong_at.isoformat(),
            "next_review_at": entry.next_review_at.isoformat(),
            "mastered": entry.mastered,
            "student_note": entry.student_note,
            "question": question,
        })

    return {"total": total, "page": page, "per_page": per_page, "items": items}


@router.post("/{entry_id}/review")
def submit_review(entry_id: int, is_correct: bool, db: Session = Depends(get_db)):
    entry = db.get(WrongAnswer, entry_id)
    if not entry:
        raise HTTPException(status_code=404, detail="错题记录不存在")

    entry.review_count += 1
    if is_correct:
        idx = min(entry.review_count, len(SM2_INTERVALS) - 1)
        entry.next_review_at = datetime.utcnow() + timedelta(days=SM2_INTERVALS[idx])
        if entry.review_count >= 4 and entry.wrong_count == 1:
            entry.mastered = True
    else:
        entry.wrong_count += 1
        entry.last_wrong_at = datetime.utcnow()
        entry.next_review_at = datetime.utcnow() + timedelta(days=1)
        entry.mastered = False

    db.commit()
    return {"ok": True, "mastered": entry.mastered, "next_review_at": entry.next_review_at.isoformat()}


@router.put("/{entry_id}/note")
def update_note(entry_id: int, data: WrongAnswerNoteUpdate, db: Session = Depends(get_db)):
    entry = db.get(WrongAnswer, entry_id)
    if not entry:
        raise HTTPException(status_code=404, detail="错题记录不存在")
    entry.student_note = data.student_note
    db.commit()
    return {"ok": True}


@router.delete("/{entry_id}")
def delete_entry(entry_id: int, db: Session = Depends(get_db)):
    entry = db.get(WrongAnswer, entry_id)
    if not entry:
        raise HTTPException(status_code=404, detail="错题记录不存在")
    db.delete(entry)
    db.commit()
    return {"ok": True}
