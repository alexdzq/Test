import json
from fastapi import APIRouter, Depends, HTTPException
from fastapi.responses import StreamingResponse
from sqlalchemy.orm import Session

from app.database import get_db, SessionLocal
from app.models import Student, ChatSession, WrongAnswer
from app.schemas import TutorChatRequest
from app.services.ai_tutor import ai_tutor
from app.services.question_bank import get_question_by_id, SUBJECT_MAP

router = APIRouter(prefix="/api/tutor", tags=["tutor"])


@router.post("/stream")
async def stream_chat(data: TutorChatRequest, db: Session = Depends(get_db)):
    student = db.get(Student, data.student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")

    question = get_question_by_id(data.question_id) if data.question_id else None
    question_content = question.get("content") if question else data.question_content
    fallback_detail = question.get("answer_detail", "") if question else ""

    chat_session = None
    if data.conversation_id:
        chat_session = db.get(ChatSession, data.conversation_id)

    history = []
    if chat_session:
        history = json.loads(chat_session.messages or "[]")
    else:
        chat_session = ChatSession(
            student_id=data.student_id,
            question_id=data.question_id,
            subject=data.subject,
            messages="[]",
        )
        db.add(chat_session)
        db.commit()
        db.refresh(chat_session)

    subject_zh = SUBJECT_MAP.get(data.subject, data.subject)
    chapter = question.get("chapter", "") if question else ""

    history.append({"role": "user", "content": data.message})

    # Extract plain values before streaming - ORM objects can't be used after session closes
    student_name = student.name
    student_grade = student.grade
    chat_session_id = chat_session.id

    async def event_stream():
        full_response = ""
        async for chunk in ai_tutor.stream_response(
            student_name=student_name,
            grade=student_grade,
            subject=subject_zh,
            chapter=chapter,
            question_content=question_content,
            conversation_history=history[:-1],
            user_message=data.message,
            fallback_detail=fallback_detail,
        ):
            full_response += chunk
            yield f"data: {json.dumps({'text': chunk}, ensure_ascii=False)}\n\n"

        history.append({"role": "assistant", "content": full_response})
        new_messages = json.dumps(history, ensure_ascii=False)
        save_db = SessionLocal()
        try:
            cs = save_db.get(ChatSession, chat_session_id)
            if cs:
                cs.messages = new_messages
                save_db.commit()
        finally:
            save_db.close()
        yield f"data: {json.dumps({'done': True, 'conversation_id': chat_session_id})}\n\n"

    return StreamingResponse(event_stream(), media_type="text/event-stream")


@router.post("/hint")
async def get_hint(
    student_id: int,
    question_id: str,
    hint_level: int = 1,
    db: Session = Depends(get_db),
):
    student = db.get(Student, student_id)
    if not student:
        raise HTTPException(status_code=404, detail="学生不存在")
    question = get_question_by_id(question_id)
    if not question:
        raise HTTPException(status_code=404, detail="题目不存在")

    subject_zh = SUBJECT_MAP.get(question.get("subject", ""), "")
    hint = await ai_tutor.get_hint(
        student_name=student.name,
        grade=student.grade,
        subject=subject_zh,
        question_content=question.get("content", ""),
        hint_level=hint_level,
        answer_detail=question.get("answer_detail", ""),
    )
    return {"hint": hint, "ai_enabled": ai_tutor.enabled}


@router.get("/sessions/{student_id}")
def list_chat_sessions(student_id: int, db: Session = Depends(get_db)):
    sessions = (
        db.query(ChatSession)
        .filter(ChatSession.student_id == student_id)
        .order_by(ChatSession.created_at.desc())
        .limit(20)
        .all()
    )
    return [
        {
            "id": s.id,
            "subject": s.subject,
            "question_id": s.question_id,
            "created_at": s.created_at.isoformat(),
            "message_count": len(json.loads(s.messages or "[]")),
        }
        for s in sessions
    ]
