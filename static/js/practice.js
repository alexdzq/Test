let sessionId = null;
let questionIds = [];
let currentIndex = 0;
let currentQuestion = null;
let correctCount = 0;
let answeredCount = 0;
let startTime = null;
let timerInterval = null;

async function startPractice() {
  const res = await fetch('/api/practice/start', {
    method: 'POST',
    headers: {'Content-Type': 'application/json'},
    body: JSON.stringify({
      student_id: STUDENT_ID,
      subject: SUBJECT,
      grade: GRADE,
      chapter: CHAPTER || null,
      session_type: CHAPTER ? 'chapter' : 'random'
    })
  });

  if (!res.ok) {
    const err = await res.json();
    alert(err.detail || '无法开始练习，请检查题库');
    return;
  }

  const data = await res.json();
  sessionId = data.session_id;
  questionIds = data.question_ids;
  correctCount = 0;
  answeredCount = 0;
  currentIndex = 0;

  document.getElementById('startScreen').classList.add('hidden');
  document.getElementById('resultScreen').classList.add('hidden');
  document.getElementById('questionScreen').classList.remove('hidden');

  startTimer();
  showQuestion(data.first_question);
}

function startTimer() {
  startTime = Date.now();
  if (timerInterval) clearInterval(timerInterval);
  timerInterval = setInterval(() => {
    const elapsed = Math.floor((Date.now() - startTime) / 1000);
    const m = String(Math.floor(elapsed / 60)).padStart(2, '0');
    const s = String(elapsed % 60).padStart(2, '0');
    document.getElementById('timer').textContent = `${m}:${s}`;
  }, 1000);
}

function showQuestion(q) {
  currentQuestion = q;
  const total = questionIds.length;
  const idx = q.index;

  document.getElementById('questionNum').textContent = `第 ${idx + 1} 题`;
  document.getElementById('scoreDisplay').textContent = `${correctCount} / ${answeredCount}`;
  document.getElementById('progressBar').style.width = `${((idx) / total) * 100}%`;

  const diffLabels = ['', '⭐ 基础', '⭐⭐ 提高', '⭐⭐⭐ 竞赛'];
  document.getElementById('qDifficulty').textContent = diffLabels[q.difficulty] || '';
  document.getElementById('qChapter').textContent = q.chapter || SUBJECT_NAME;
  document.getElementById('questionContent').textContent = q.content;
  document.getElementById('feedback').classList.add('hidden');

  if (q.type === 'single_choice' && q.options) {
    document.getElementById('choiceOptions').classList.remove('hidden');
    document.getElementById('textInput').classList.add('hidden');
    const opts = document.getElementById('choiceOptions');
    opts.innerHTML = Object.entries(q.options).map(([k, v]) => `
      <button onclick="submitChoiceAnswer('${k}')"
              class="choice-btn w-full text-left px-4 py-3 rounded-xl border border-gray-200 hover:border-indigo-400 hover:bg-indigo-50 transition-all text-gray-700"
              data-key="${k}">
        <span class="font-medium text-indigo-600 mr-2">${k}.</span>${v}
      </button>
    `).join('');
  } else {
    document.getElementById('choiceOptions').classList.add('hidden');
    document.getElementById('textInput').classList.remove('hidden');
    document.getElementById('answerInput').value = '';
    document.getElementById('answerInput').focus();
  }

  if (typeof MathJax !== 'undefined') {
    MathJax.typesetPromise([
      document.getElementById('questionContent'),
      document.getElementById('choiceOptions')
    ]).catch(() => {});
  }
}

async function submitChoiceAnswer(key) {
  document.querySelectorAll('.choice-btn').forEach(btn => btn.disabled = true);
  await doSubmit(key);
}

async function submitAnswer() {
  const val = document.getElementById('answerInput').value.trim();
  if (!val) return;
  await doSubmit(val);
}

async function doSubmit(answer) {
  const timeSpent = Math.floor((Date.now() - startTime) / 1000);

  const res = await fetch(`/api/practice/${sessionId}/answer`, {
    method: 'POST',
    headers: {'Content-Type': 'application/json'},
    body: JSON.stringify({
      session_id: sessionId,
      question_id: currentQuestion.id,
      student_answer: answer,
      time_spent_secs: timeSpent
    })
  });

  const data = await res.json();
  answeredCount++;
  if (data.is_correct) correctCount++;
  document.getElementById('scoreDisplay').textContent = `${correctCount} / ${answeredCount}`;

  showFeedback(data, answer);

  if (data.session_complete) {
    document.getElementById('nextBtn').textContent = '查看结果';
    document.getElementById('nextBtn').onclick = showResult;
  } else if (data.next_question) {
    document.getElementById('nextBtn').onclick = () => showQuestion(data.next_question);
  }
}

function showFeedback(data, userAnswer) {
  const feedbackEl = document.getElementById('feedback');
  feedbackEl.classList.remove('hidden');

  const icon = data.is_correct ? '✅' : '❌';
  const text = data.is_correct ? '回答正确！' : `回答错误`;
  document.getElementById('feedbackIcon').textContent = icon;
  document.getElementById('feedbackText').textContent = text;
  document.getElementById('feedbackText').className = `font-semibold text-lg ${data.is_correct ? 'text-green-700' : 'text-red-700'}`;

  if (!data.is_correct) {
    document.getElementById('correctAnswer').textContent = `正确答案：${data.correct_answer}`;
    // 高亮选择题正确答案
    document.querySelectorAll('.choice-btn').forEach(btn => {
      if (btn.dataset.key === data.correct_answer) {
        btn.className = btn.className + ' border-green-400 bg-green-50';
      } else if (btn.dataset.key === userAnswer) {
        btn.className = btn.className + ' border-red-300 bg-red-50';
      }
    });
    if (AI_ENABLED) {
      document.getElementById('askAiBtn').classList.remove('hidden');
    }
  } else {
    document.getElementById('correctAnswer').textContent = '';
    document.getElementById('askAiBtn').classList.add('hidden');
  }

  document.getElementById('answerDetail').innerHTML = marked.parse(data.answer_detail || '');
  if (typeof MathJax !== 'undefined') {
    MathJax.typesetPromise([document.getElementById('answerDetail')]).catch(() => {});
  }

  document.getElementById('nextBtn').textContent = '下一题 →';
}

function nextQuestion() {}  // 动态替换

function askAI() {
  if (!currentQuestion) return;
  window.location.href = `/student/${STUDENT_ID}/tutor?subject=${SUBJECT}&question_id=${currentQuestion.id}`;
}

async function showResult() {
  if (timerInterval) clearInterval(timerInterval);
  document.getElementById('questionScreen').classList.add('hidden');
  document.getElementById('resultScreen').classList.remove('hidden');

  const rate = answeredCount ? Math.round(correctCount / answeredCount * 100) : 0;
  let emoji = rate >= 80 ? '🎉' : rate >= 60 ? '👍' : '💪';
  let msg = rate >= 80 ? '优秀！继续保持！' : rate >= 60 ? '不错，再接再厉！' : '加油！多多练习！';

  document.getElementById('resultEmoji').textContent = emoji;
  document.getElementById('resultStats').innerHTML = `
    <div class="text-4xl font-bold text-indigo-600 mb-2">${rate}%</div>
    <div class="text-gray-500 mb-1">答对 ${correctCount} / ${answeredCount} 题</div>
    <div class="text-gray-400 text-sm">${msg}</div>
  `;
}
