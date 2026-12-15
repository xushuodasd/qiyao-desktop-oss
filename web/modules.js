// Bundled page modules have stable IDs. Saved layouts reference IDs only.
// A module mounts its own view in the supplied element and reuses the app services.
window.QyModules = Object.freeze([
  {id:'assistant',label:'助理',icon:'assistant',mount:(body,app)=>app.assistant(body)},
  {id:'extensions',label:'扩展中心',icon:'extensions',mount:(body,app,category)=>app.studio('extensions',body,category)},
  {id:'docs',label:'资料库',icon:'docs',mount:(body,app)=>app.docs(body)},
  {id:'automations',label:'定时任务',icon:'automations',mount:(body,app)=>app.studio('automations',body)}
]);
