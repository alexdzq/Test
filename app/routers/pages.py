import json
from fastapi import APIRouter, Depends, HTTPException, Request
from fastapi.responses import HTMLResponse
from fastapi.templating import Jinja2Templates
from sqlalchemy.orm import Session
from datetime import datetime

from app.database import get_db
from app.models import Student, PracticeSession, WrongAnswer
from app.services import question_bank as qb
from app.services.resource_fetcher import get_all_resources
from app.services.ai_tutor import ai_tutor

router = APIRouter(tags=["pages"])
templates = Jinja2Templates(directory="templates")


@router.get("/", response_class=HTMLResponse)
def home(request: Request, db: Session = Depends(get_db)):
    students = db.query(Student).order_by(Student.last_active_at.desc()).all()
    return templates.TemplateResponse("index.html", {"request": request, "students": students})


@router.get("/student/{student_id}/dashboard", response_class=HTMLResponse)
def dashboard(student_id: int, request: Request, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    subjects = qb.GRADE_SUBJECTS.get(student.grade, [])
    subject_stats = []
    for sub in subjects:
        sessions = db.query(PracticeSession).filter(
            PracticeSession.student_id == student_id,
            PracticeSession.subject == sub,
            PracticeSession.completed_at.isnot(None),
        ).all()
        total = sum(s.total for s in sessions)
        correct = sum(s.correct for s in sessions)
        wrong_count = db.query(WrongAnswer).filter(
            WrongAnswer.student_id == student_id,
            WrongAnswer.subject == sub,
            WrongAnswer.mastered == False,
        ).count()
        subject_stats.append({
            "code": sub,
            "name": qb.SUBJECT_MAP.get(sub, sub),
            "icon": qb.SUBJECT_ICON.get(sub, "📚"),
            "color": qb.SUBJECT_COLOR.get(sub, "#6B7280"),
            "total_done": total,
            "correct_rate": round(correct / total * 100, 1) if total else 0,
            "wrong_count": wrong_count,
        })

    due_review = db.query(WrongAnswer).filter(
        WrongAnswer.student_id == student_id,
        WrongAnswer.mastered == False,
        WrongAnswer.next_review_at <= datetime.utcnow(),
    ).count()

    return templates.TemplateResponse("dashboard.html", {
        "request": request,
        "student": student,
        "subject_stats": subject_stats,
        "due_review": due_review,
        "ai_enabled": ai_tutor.enabled,
    })


@router.get("/student/{student_id}/subjects/{subject}", response_class=HTMLResponse)
def subject_detail(student_id: int, subject: str, request: Request, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    chapters = qb.get_chapters(subject, student.grade)
    curriculum = qb.load_curriculum()
    grade_key = f"grade{student.grade}"
    subject_curriculum = curriculum.get(grade_key, {}).get(subject, {})

    return templates.TemplateResponse("subjects.html", {
        "request": request,
        "student": student,
        "subject": subject,
        "subject_name": qb.SUBJECT_MAP.get(subject, subject),
        "subject_icon": qb.SUBJECT_ICON.get(subject, "📚"),
        "subject_color": qb.SUBJECT_COLOR.get(subject, "#6B7280"),
        "chapters": chapters,
        "curriculum": subject_curriculum,
    })


@router.get("/student/{student_id}/practice/{subject}", response_class=HTMLResponse)
def practice_page(
    student_id: int,
    subject: str,
    chapter: str | None = None,
    request: Request = None,
    db: Session = Depends(get_db),
):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    return templates.TemplateResponse("practice.html", {
        "request": request,
        "student": student,
        "subject": subject,
        "subject_name": qb.SUBJECT_MAP.get(subject, subject),
        "chapter": chapter or "",
        "ai_enabled": ai_tutor.enabled,
    })


@router.get("/student/{student_id}/tutor", response_class=HTMLResponse)
def tutor_page(
    student_id: int,
    subject: str = "math",
    question_id: str | None = None,
    request: Request = None,
    db: Session = Depends(get_db),
):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    question = qb.get_question_by_id(question_id) if question_id else None

    return templates.TemplateResponse("tutor.html", {
        "request": request,
        "student": student,
        "subject": subject,
        "subject_name": qb.SUBJECT_MAP.get(subject, subject),
        "question": question,
        "ai_enabled": ai_tutor.enabled,
        "subjects": qb.GRADE_SUBJECTS.get(student.grade, []),
        "subject_map": qb.SUBJECT_MAP,
    })


@router.get("/student/{student_id}/wrong-book", response_class=HTMLResponse)
def wrong_book_page(student_id: int, request: Request, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    due_count = db.query(WrongAnswer).filter(
        WrongAnswer.student_id == student_id,
        WrongAnswer.mastered == False,
        WrongAnswer.next_review_at <= datetime.utcnow(),
    ).count()

    total_wrong = db.query(WrongAnswer).filter(
        WrongAnswer.student_id == student_id,
        WrongAnswer.mastered == False,
    ).count()

    return templates.TemplateResponse("wrong_book.html", {
        "request": request,
        "student": student,
        "due_count": due_count,
        "total_wrong": total_wrong,
        "subject_map": qb.SUBJECT_MAP,
        "subjects": qb.GRADE_SUBJECTS.get(student.grade, []),
    })


@router.get("/student/{student_id}/progress", response_class=HTMLResponse)
def progress_page(student_id: int, request: Request, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    return templates.TemplateResponse("progress.html", {
        "request": request,
        "student": student,
        "subject_map": qb.SUBJECT_MAP,
        "subject_color": qb.SUBJECT_COLOR,
    })


@router.get("/resources", response_class=HTMLResponse)
def resources_page(
    subject: str | None = None,
    grade: int | None = None,
    request: Request = None,
):
    data = get_all_resources(subject=subject, grade=grade)
    return templates.TemplateResponse("resources.html", {
        "request": request,
        "platforms": data["platforms"],
        "subject_links": data["subject_links"],
        "exam_papers": data["exam_papers"],
        "subject_map": qb.SUBJECT_MAP,
        "selected_subject": subject,
        "selected_grade": grade,
    })
