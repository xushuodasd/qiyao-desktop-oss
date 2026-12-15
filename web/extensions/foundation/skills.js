(() => {
  'use strict';

  const id = 'foundation-skills';
  const definitions = {
    [id]: {
      type: '插件',
      name: '基础技能',
      summary: '自动应用前端设计与办公规范，交付前核对界面、内容和文件。',
      aliases: 'Hallmark 前端 UI 审美 Hermes Word Excel PowerPoint 办公',
      group: '七曜内置',
      permission: '随七曜启用。当任务匹配时，规范会加入本轮模型请求。'
    }
  };

  const frontendTarget = /前端|界面|页面|网页|网站|落地页|主页|后台面板|控制台|仪表盘|组件|侧栏|顶栏|弹窗|按钮|导航栏|输入框|对话框|表单|控件|交互|视觉稿|\b(?:UI|UX|front[- ]?end|web\s?(?:site|page|app)|dashboard|landing page|design system|CSS|button|modal|sidebar|navbar|layout|responsive)\b/iu;
  const designAction = /做|建|设计|重画|改|美化|优化|调整|重构|还原|实现|修复|排版|动效|审美|对齐|留白|间距|配色|好看|太丑|太挤|AI\s*味|\b(?:build|create|design|redesign|implement|restyle|polish|refine|audit|adjust|fix|improve|style|spacing|typography)\b/iu;
  const designFollowUp = /^(?:请|还要|这个|这里|再)?\s*(?:紧凑|简洁|好看|宽|窄|大|小)(?:一点儿?|一些|点儿?)\s*[。.!！]*$/u;
  const directFrontendBuild = /(?:写|搭)(?:一个|一套|个)?\s*(?:界面|页面|网页|网站|组件|HTML|CSS|React|Vue)/iu;
  // An explicit non-interface delivery keeps its own skill and does not inherit the design guide.
  const noInterface = /(?:不做|不用做|无需|别做)(?:再)?(?:前端|界面|页面|UI)|(?:不要|不需要)(?:再)?(?:前端|界面|UI)|(?:不做|不用做|无需|不要|不需要|别做)(?:再)?(?:做|开发|实现|写)(?:前端|界面|页面|UI)|\b(?:no|without|skip)\s+(?:the\s+)?(?:ui|front[- ]?end|interface)\b|(?:backend|script|command[- ]line)[- ]only/iu;
  const designTask = text =>
    !noInterface.test(text) && (/\bhallmark\b/iu.test(text) || directFrontendBuild.test(text)
      || (frontendTarget.test(text) && designAction.test(text))
      || window.QyCodingWorkflow?.businessGoal(text) === 'interface');
  const officeTypes = [
    ['word', /\b(?:Word|DOCX)\b|公文|工作报告|汇报材料|文档排版/iu],
    ['slides', /\b(?:PPTX?|PowerPoint|slides?|slide deck)\b|幻灯片|演示文稿|汇报页/iu],
    ['sheet', /\b(?:Excel|XLSX?|CSV|TSV|spreadsheets?|workbooks?)\b|电子表格|数据表|汇总表|对账表|透视表|工作簿|台账|表格公式|公式下拉/iu]
  ];
  const officeTask = /会议记录|会议材料|会议纪要|会议摘要|周报|月报|季报|日报|工作总结|项目汇报|进度简报|跟进邮件|商务邮件|通知函|行动清单|交接清单|把.{0,35}整理成.{0,8}(?:文档|表格|清单)|\b(?:meeting (?:notes|minutes|summary)|weekly report|status update|business email|action items)\b/iu;

  const design = [
    '【前端 UI 设计】',
    '先明确用户最常做的动作，再确定信息层次、对齐线和留白。实际改界面时先看项目里的设计规范、主题变量和同类页面，沿用项目的组件和交互约定。仅讨论方案时，根据已给信息说明排布和验收要点，简要注明必要的假设。',
    '用真实内容组织画面。去掉模板化装饰，包括无信息的徽章、嵌套卡片、默认紫蓝渐变和无关插图。只在能区分状态或引导操作时用强调色，不杜撰指标、品牌、评价或产品功能。',
    '让主操作、反馈和撤销清楚可达。交互要有可见的键盘焦点，动画支持减少动态效果。实际改动后，用可用的预览或测试核对目标窗口、窄视口、文本溢出和改到的关键状态。汇报时区分看到的结果与尚未验证的部分。'
  ].join('\n');
  const office = [
    '【通用办公】',
    '按交付用途选结构，先给读者需要的结论和行动。会议纪要和周报优先列决定、进展、阻碍和后续。只有材料能支持时才填负责人、日期和数字，对来源不明或待定的项注明。同一事实只在最合适的一处写。删掉模板占位和写作自述。',
    '编辑已有文件时，先读取原件，按请求修改必要内容，避免丢失未改动的结构、数据、格式和公式。用文件工具或七曜指定的导出方式交付。实际保存文件后重新读取或预览，核对内容与提交范围。只凭实际结果确认已保存或已验证。'
  ].join('\n');
  const officeChecks = {
    word: 'Word 重点核对标题层级、表格和分页。能预览时检查字体替换、分页和表格越界；只核对文本时准确说明。',
    slides: 'PPT 每页表达一个结论。优先沿用原有母版和版式，逐页检查标题、图表单位、对齐与内容截断；用实际预览或渲染核对视觉结果。',
    sheet: 'Excel 或 CSV 保留原始表头、数据类型和单位。核对关键公式、引用、汇总与样本行。能重算时验证结果，未重算时明确说明。'
  };

  function instructions(input, {format, document = false, designReview = false, interfaceTask, previousInput = '', previousInterface} = {}) {
    const task = String(input || '').normalize('NFKC');
    const officeFormats = new Set(officeTypes.filter(([, pattern]) => pattern.test(task)).map(([key]) => key));
    const formats = {docx:'word', pptx:'slides', slides:'slides', xlsx:'sheet', csv:'sheet'};
    if (Object.hasOwn(formats, format)) officeFormats.add(formats[format]);

    const guides = [];
    if (designReview || (interfaceTask ?? designTask(task)) || (designFollowUp.test(task) && (previousInterface ?? designTask(previousInput)))) guides.push(design);
    if (document || officeFormats.size || officeTask.test(task)) {
      guides.push(office, ...[...officeFormats].map(key => officeChecks[key]));
    }
    return guides.length ? '\n\n' + guides.join('\n') : '';
  }

  window.QyFoundation = {id, definitions, instructions, designTask};
})();
