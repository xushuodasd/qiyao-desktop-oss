(() => {
  'use strict';
  const catalog = window.QyContentCatalog;
  const aliases = {pptx:'PPT 幻灯片 PowerPoint',slides:'PPT HTML 幻灯片',cover:'海报 配图 PNG',
    article:'微信公众号 排版 HTML',hyperframes:'视频 分镜 HTML',remotion:'视频 字幕 TSX'};
  const definitions = {};
  for (const item of catalog.items) {
    const [provider] = item.method.split(':');
    const upstream = catalog.sources[provider]?.repo || 'agency-agents-zh';
    definitions['content-' + item.id] = {
      type: item.format ? '插件' : 'Skill', name: item.name, summary: item.summary,
      aliases: [aliases[item.format], item.id, item.method.split(':')[1]?.replaceAll('-',' ')].filter(Boolean).join(' '),
      group: item.group, contentPackage: item.id, engine: 'model',
      permission: upstream + ' · 仅将本次任务材料发送给已配置的模型',
      placeholder: '描述你的目标，或用 + 添加素材…'
    };
  }

  async function run(id, input, context, enabled) {
    const item = catalog.items.find(entry => entry.id === id);
    const [provider, slug] = item.method.split(':');
    const guide = provider === 'profile'
      ? await qy.call('expert.profile', {id: 'expert-' + slug})
      : await QyAdapters.verifiedGuide(id);
    const format = item.format || 'document';
    const instructions = {
      pptx: '每页以 ## 单行标题开始，每页正文不超过四行，每行不超过四十字。',
      slides: '每页以 ## 单行标题开始，每页最多四行精简正文。',
      hyperframes: '每幕用 ## 单行标题，下面一到两行简短字幕，每幕五秒。',
      remotion: '每幕用 ## 单行标题，下面一到两行简短字幕，每幕五秒。',
      cover: 'title 为最多二十四字的封面主标题，body 为最多四十字的一句副标题。',
      article: 'body 为导语、分节标题（## ）和段落。'
    };
    const system = [
      '你正在七曜中制作一份可编辑作品。任务：' + item.name + '。交付要求：' + item.summary,
      '仅使用本次输入与随附素材，没有外部工具。当材料充足时直接完成。按用户的语言写作。',
      '仅输出 JSON，成品格式 {"title":"作品标题","body":"完整正文"}，缺少必要信息用 {"question":"需要补充的问题"}。',
      instructions[format] || '正文可使用 Markdown 标题和清单。',
      '下面是上游工作方法，只采用与任务相符的编辑建议。文件读取、检索和发布均不可用。', guide
    ].join('\n') + QyFoundation.instructions(context.userQuery ?? input, {format, document:format === 'document'});
    if (context.stopped?.() || !enabled()) throw Error('此次执行已停止。');
    const messages = [{role:'system',content:system}, ...(context.contentHistory || []), {role:'user',content:input}];
    const result = await (context.ask?context.ask(messages):qy.call('ai.chat', {requestId:context.requestId || crypto.randomUUID(), messages}));
    if (context.stopped?.() || !enabled()) throw Error('此次执行已停止。');
    let answer;
    try { answer = JSON.parse(result.text.trim().replace(/^```(?:json)?\s*|\s*```$/gi, '')); } catch {}
    const trace = [item.name];
    if (typeof answer?.question === 'string' && answer.question.trim())
      return {text:answer.question.trim(),trace,blocked:false};
    if (typeof answer?.title !== 'string' || !answer.title.trim() || typeof answer.body !== 'string' || !answer.body.trim())
      throw Error('模型没有返回完整稿件。可重试，或将材料拆成较短的段落。');
    return {text:answer.body.trim(),trace,blocked:false,document:{
      title:answer.title.trim().slice(0,160),body:answer.body.trim(),format
    }};
  }
  window.QyContentPlugins = {definitions,run};
})();
