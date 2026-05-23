from pydantic_settings import BaseSettings
from functools import lru_cache


class Settings(BaseSettings):
    anthropic_api_key: str = ""
    claude_model: str = "claude-haiku-4-5"
    database_url: str = "sqlite:///./data/tutor.db"
    max_tokens_per_day: int = 50000
    app_port: int = 8000
    debug: bool = False

    class Config:
        env_file = ".env"
        env_file_encoding = "utf-8"


@lru_cache
def get_settings() -> Settings:
    return Settings()
