from fastapi import APIRouter
from app.services.resource_fetcher import get_all_resources, get_exam_papers

router = APIRouter(prefix="/api/resources", tags=["resources"])


@router.get("/links")
def get_resource_links(subject: str | None = None, grade: int | None = None):
    return get_all_resources(subject=subject, grade=grade)


@router.get("/exam-papers")
def list_exam_papers():
    return {"exam_papers": get_exam_papers()}
