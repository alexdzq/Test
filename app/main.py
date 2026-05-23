from fastapi import FastAPI
from fastapi.staticfiles import StaticFiles
from fastapi.middleware.cors import CORSMiddleware

from app.database import init_db
from app.routers import pages, students, practice, tutor, progress, resources, wrong_book

app = FastAPI(title="上海初中学习辅导系统", version="1.0.0")

app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_methods=["*"],
    allow_headers=["*"],
)

app.mount("/static", StaticFiles(directory="static"), name="static")

app.include_router(pages.router)
app.include_router(students.router)
app.include_router(practice.router)
app.include_router(tutor.router)
app.include_router(progress.router)
app.include_router(resources.router)
app.include_router(wrong_book.router)


@app.on_event("startup")
def startup():
    init_db()
