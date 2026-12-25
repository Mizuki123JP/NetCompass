// NetCompass 用の翻訳スクリプト（Google Apps Script）
// 下の合言葉を、自分だけの長い英数字（16文字以上）に書き換えてください。
const TOKEN = 'CHANGE_ME';

function doPost(e) {
  try {
    const req = JSON.parse(e.postData.contents);
    if (TOKEN === 'CHANGE_ME' || TOKEN.length < 16) return reply({ error: 'setup' });
    if (req.token !== TOKEN) return reply({ error: 'token' });
    const texts = req.texts.map(function (t) {
      return t.trim() ? LanguageApp.translate(t, '', req.target) : t;
    });
    return reply({ texts: texts });
  } catch (err) {
    const quota = /too many times|limit/i.test(String(err));
    return reply({ error: quota ? 'quota' : 'failed' });
  }
}

function reply(obj) {
  return ContentService.createTextOutput(JSON.stringify(obj)).setMimeType(ContentService.MimeType.JSON);
}
