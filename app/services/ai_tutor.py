import json
from typing import AsyncIterator
from app.config import get_settings

settings = get_settings()

SYSTEM_PROMPT = """你是一位专为上海初中生（沪教版/部编版教材）设计的学习辅导老师，具备以下特点：

1. **教学风格**：循序渐进，先给提示引导学生思考，不直接给出答案；鼓励为主，语言亲切适合初中生
2. **解题格式**："思路分析 → 分步解答 → 规律总结"三段式，条理清晰
3. **数学公式**：行内公式用 $...$，块级公式用 $$...$$（MathJax 格式）
4. **上海特色**：熟悉上海中考考点，适时告知该知识点在中考中的考查方式和频率
5. **回复长度**：一般控制在 300 字以内；学生要求详细讲解时可适当放开

当前学生：{name}，初{grade_str}，科目：{subject}
当前章节：{chapter}
{question_block}"""

FALLBACK_PREFACE = "**📚 本题解析**（AI 辅导升级后可获得个性化讲解）\n\n"


class AITutor:
    def __init__(self):
        self.enabled = bool(settings.anthropic_api_key)
        self._client = None

    def _get_client(self):
        if self._client is None:
            import anthropic
            self._client = anthropic.AsyncAnthropic(api_key=settings.anthropic_api_key)
        return self._client

    async def stream_response(
        self,
        student_name: str,
        grade: int,
        subject: str,
        chapter: str,
        question_content: str | None,
        conversation_history: list[dict],
        user_message: str,
        fallback_detail: str = "",
    ) -> AsyncIterator[str]:
        if not self.enabled:
            yield FALLBACK_PREFACE
            yield fallback_detail or "暂无内置解析，请配置 ANTHROPIC_API_KEY 以启用 AI 辅导。"
            return

        grade_str = ["一", "二", "三"][grade - 7]
        question_block = f"当前题目：{question_content}" if question_content else ""

        system = SYSTEM_PROMPT.format(
            name=student_name,
            grade_str=grade_str,
            subject=subject,
            chapter=chapter,
            question_block=question_block,
        )

        trimmed = conversation_history[-6:]
        messages = trimmed + [{"role": "user", "content": user_message}]

        client = self._get_client()
        async with client.messages.stream(
            model=settings.claude_model,
            max_tokens=1024,
            system=system,
            messages=messages,
        ) as stream:
            async for text in stream.text_stream:
                yield text

    async def get_hint(
        self,
        student_name: str,
        grade: int,
        subject: str,
        question_content: str,
        hint_level: int = 1,
        answer_detail: str = "",
    ) -> str:
        if not self.enabled:
            if hint_level == 3:
                return FALLBACK_PREFACE + answer_detail
            return f"提示：请仔细阅读题目，尝试找出关键信息。（AI 辅导未启用，配置 API Key 后可获得个性化提示）"

        hint_instructions = {
            1: "只给一个方向性提示（1-2句），不涉及具体步骤，引导学生自己思考。",
            2: "给出解题的第一步，然后停下来，鼓励学生继续。",
            3: "给出完整解题步骤，每步说明原因，使用三段式（思路→步骤→规律）。",
        }

        grade_str = ["一", "二", "三"][grade - 7]
        prompt = f"""学生 {student_name}（初{grade_str}，{subject}）在做这道题：

{question_content}

请按要求提供提示：{hint_instructions.get(hint_level, hint_instructions[1])}"""

        client = self._get_client()
        response = await client.messages.create(
            model=settings.claude_model,
            max_tokens=512,
            messages=[{"role": "user", "content": prompt}],
        )
        return response.content[0].text


ai_tutor = AITutor()
