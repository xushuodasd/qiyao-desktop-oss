'use strict';
const assert=require('node:assert/strict');
require('../web/vendor/superpowers/skills.js');
require('../web/vendor/superpowers/resources.js');
require('../web/pi-engine.js');
require('../web/coding-profile.js');

const signal=new AbortController().signal;
const load=async (name,resource,scope)=>{
  const tool=QyCoding.tool(scope);
  const result=await tool.execute('fixture',{name,...(resource?{resource}:{})},signal);
  return JSON.parse(result.content[0].text);
};

(async()=>{
  const guides={
    brainstorming:['builder-check-prompt.md'],
    'writing-plans':[],
    'systematic-debugging':['root-cause-tracing.md','defense-in-depth.md','condition-based-waiting.md'],
    'test-driven-development':['writing-good-tests.md'],
    'requesting-code-review':['code-reviewer.md'],
    'verification-before-completion':[]
  };
  for(const [name,resources] of Object.entries(guides)){
    const entry=await load(name);
    assert.equal(entry.version,'7.0.2');
    assert.equal(entry.commit,'22f0b463e7a5e579904dd6211a520321035526f7');
    assert.deepEqual(entry.resources,resources);
    for(const match of entry.guide.matchAll(/\[[^\]]+\]\(([^/:\s]+\.md)\)|\x60([^/:\s]*[a-z][-a-z]+\.md)\x60/gu)){
      assert.ok(resources.includes(match[1]||match[2]),'Unreachable supporting file in '+name);
    }
    assert.doesNotMatch(entry.guide,/superpowers:(?:executing-plans|subagent-driven-development|using-git-worktrees)|general-purpose|visual-companion\.md/u);
    for(const resource of resources){
      const {guide}=await load(name,resource);
      assert.ok(guide.startsWith('# '));
      assert.doesNotMatch(guide,/find-polluter\.sh|condition-based-waiting-example\.ts|superpowers:writing-skills|general-purpose/u);
    }
  }
  const plan=await load('writing-plans');
  assert.match(plan.guide,/prepare_coding_task/u);
  assert.match(plan.guide,/delegate_project_work/u);
  assert.doesNotMatch(plan.guide,/git commit -m/u);
  assert.match((await load('requesting-code-review')).guide,/delegate_project_review.+role=review/u);
  assert.match((await load('requesting-code-review')).guide,/inspect_project_git/u);
  assert.match((await load('requesting-code-review',undefined,'child')).guide,/交给主任务/u);
  assert.match((await load('test-driven-development','writing-good-tests.md','child')).guide,/Every test exercises the real thing/u);
  await assert.rejects(()=>load('requesting-code-review','../writing-good-tests.md'),/资源/u);
  await assert.rejects(()=>load('verification-before-completion','code-reviewer.md'),/资源/u);
  console.log('PASS all six coding skills, pinned references and executable Qiyao profiles');
})().catch(error=>{console.error(error);process.exitCode=1;});
