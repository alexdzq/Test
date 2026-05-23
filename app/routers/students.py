import random
from fastapi import APIRouter, Depends, HTTPException
from sqlalchemy.orm import Session
from datetime import datetime

from app.database import get_db
from app.models import Student
from app.schemas import StudentCreate, StudentOut

router = APIRouter(prefix="/api/students", tags=["students"])

AVATAR_COLORS = [
    "#4F46E5", "#DC2626", "#059669", "#D97706",
    "#7C3AED", "#DB2777", "#0284C7", "#16A34A",
]


@router.post("", response_model=StudentOut)
def create_student(data: StudentCreate, db: Session = Depends(get_db)):
    if not 7 <= data.grade <= 9:
        raise HTTPException(status_code=400, detail="年级必须为 7、8 或 9")
    if not data.name.strip():
        raise HTTPException(status_code=400, detail="姓名不能为空")
    student = Student(
        name=data.name.strip(),
        grade=data.grade,
        avatar_color=random.choice(AVATAR_COLORS),
    )
    db.add(student)
    db.commit()
    db.refresh(student)
    return student


@router.get("", response_model=list[StudentOut])
def list_students(db: Session = Depends(get_db)):
    return db.query(Student).order_by(Student.last_active_at.desc()).all()


@router.get("/{student_id}", response_model=StudentOut)
def get_student(student_id: int, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")
    student.last_active_at = datetime.utcnow()
    db.commit()
    return student


@router.delete("/{student_id}")
def delete_student(student_id: int, db: Session = Depends(get_db)):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")
    db.delete(student)
    db.commit()
    return {"ok": True}
