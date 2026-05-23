let conversationId = null;
const chatHistory = [];

function setSubject(code) {
  currentSubject = code;
  currentQuestionId = '';
  document.querySelectorAll('[id^=subBtn_]').forEach(btn => {
    btn.className = 'w-full text-left px-3 py-2 rounded-xl text-sm transition-colors text-gray-600 hover:bg-gray-50';
  });
  const el = document.getElementById(`subBtn_${code}`);
  if (el) el.className = 'w-full text-left px-3 py-2 rounded-xl text-sm transition-colors bg-indigo-50 text-indigo-700 font-medium';
}

function setQuickMsg(msg) {
  document.getElementById('messageInput').value = msg;
  document.getElementById('messageInput').focus();
}

async function sendMessage() {
  const input = document.getElementById('messageInput');
  const message = input.value.trim();
  if (!message) return;

  input.value = '';
  appendUserMessage(message);

  const sendBtn = document.getElementById('sendBtn');
  sendBtn.disabled = true;
  sendBtn.textContent = '发送中...';

  const aiDiv = appendAIMessage('');

  try {
    const res = await fetch('/api/tutor/stream', {
      method: 'POST',
      headers: {'Content-Type': 'application/json'},
      body: JSON.stringify({
        student_id: STUDENT_ID,
        subject: currentSubject,
        question_id: currentQuestionId || null,
        message: message,
        conversation_id: conversationId
      })
    });

    if (!res.ok) throw new Error('请求失败');

    const reader = res.body.getReader();
    const decoder = new TextDecoder();
    let fullText = '';

    while (true) {
      const {done, value} = await reader.read();
      if (done) break;

      const chunk = decoder.decode(value, {stream: true});
      const lines = chunk.split('\n');
      for (const line of lines) {
        if (!line.startsWith('data: ')) continue;
        try {
          const data = JSON.parse(line.slice(6));
          if (data.text) {
            fullText += data.text;
            aiDiv.querySelector('.ai-content').innerHTML = marked.parse(fullText);
            if (typeof MathJax !== 'undefined') {
              MathJax.typesetPromise([aiDiv]).catch(() => {});
            }
          }
          if (data.conversation_id) {
            conversationId = data.conversation_id;
          }
        } catch {}
      }
    }

    // 自动滚动到底部
    const history = document.getElementById('chatHistory');
    history.scrollTop = history.scrollHeight;

  } catch (err) {
    aiDiv.querySelector('.ai-content').innerHTML = '<span class="text-red-500 text-sm">发送失败，请重试</span>';
  } finally {
    sendBtn.disabled = false;
    sendBtn.textContent = '发送';
  }
}

function appendUserMessage(text) {
  const el = document.createElement('div');
  el.className = 'flex justify-end';
  el.innerHTML = `
    <div class="max-w-xs lg:max-w-md bg-indigo-600 text-white rounded-2xl rounded-tr-md px-4 py-3 text-sm">
      ${escapeHtml(text)}
    </div>`;
  document.getElementById('chatHistory').appendChild(el);
  scrollToBottom();
}

function appendAIMessage(text) {
  const el = document.createElement('div');
  el.className = 'flex gap-3';
  el.innerHTML = `
    <div class="w-8 h-8 bg-purple-100 rounded-full flex items-center justify-center flex-shrink-0 text-sm">🤖</div>
    <div class="flex-1 bg-gray-50 rounded-2xl rounded-tl-md px-4 py-3 text-sm text-gray-800">
      <div class="ai-content prose prose-sm max-w-none">${text || '<span class="animate-pulse text-gray-400">正在思考...</span>'}</div>
    </div>`;
  document.getElementById('chatHistory').appendChild(el);
  scrollToBottom();
  return el;
}

function scrollToBottom() {
  const history = document.getElementById('chatHistory');
  history.scrollTop = history.scrollHeight;
}

function escapeHtml(text) {
  return text.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');
}

// 初始化 MathJax 在侧边栏题目上
document.addEventListener('DOMContentLoaded', () => {
  const sideQ = document.getElementById('sideQuestion');
  if (sideQ && typeof MathJax !== 'undefined') {
    MathJax.typesetPromise([sideQ]).catch(() => {});
  }
});
