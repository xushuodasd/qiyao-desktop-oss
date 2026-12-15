'use strict';

const assert=require('node:assert/strict');
const {createRequire}=require('node:module');
const path=require('node:path');
const worker=path.resolve(process.argv[2]||path.join(__dirname,'../tools/automation'));
const fromWorker=createRequire(path.join(worker,'article-reader.cjs'));
const {chromium}=fromWorker('playwright-core');
const {readArticle}=fromWorker('./article-reader.cjs');

async function main(){
  const browser=await chromium.launch({executablePath:process.env.QIYAO_TEST_CHROME||
    path.join(process.env.ProgramFiles,'Google/Chrome/Application/chrome.exe'),headless:true,chromiumSandbox:true});
  try{
    const page=await browser.newPage({offline:true});
    const first='The conservation team repaired weather shelters and added accessible trail markers. The first reopening will happen on Saturday.';
    const second='The reserve has published a two-month restoration schedule. Visitors can consult the trail map before their trip and check closures at each entrance.';
    await page.setContent('<title>Restoration update</title><meta name="author" content="Annie Chen">'+
      '<meta property="article:published_time" content="2026-11-26"><style>.hidden {display:none}</style>'+
      '<nav>Navigation only</nav><main><article><h1>Restoration update</h1><p>'+first+'</p><p>'+second+'</p>'+
      '<p class="hidden">HIDDEN TEXT</p><form><textarea>FORM_SECRET</textarea></form>'+
      '<details><summary>More</summary><p>UNCHECKED DETAILS</p></details></article></main>');
    const article=await readArticle(browser,page);
    assert(article,'reader should recognize the article text');
    assert.equal(article.title,'Restoration update');
    assert.equal(article.byline,'Annie Chen');
    assert.equal(article.publishedTime,'2026-11-26');
    assert(article.text.includes(first+'\n\n'+second));
    assert(!/Navigation only|HIDDEN TEXT|FORM_SECRET|UNCHECKED DETAILS/.test(article.text));
    assert.equal(await page.locator('textarea').textContent(),'FORM_SECRET','the live page must remain intact');

    await page.setContent('<main><button>下一页</button></main>');
    assert.equal(await readArticle(browser,page),null,'a page without article text should fall back');

    await page.setContent('<article><p>'+first.repeat(110)+'</p></article>');
    const longArticle=await readArticle(browser,page);
    assert.equal(longArticle.text.length,9500);
    assert(longArticle.truncated);
    await page.setContent('<article><p>'+first+second+'</p>'+'<div>x</div>'.repeat(8100)+'</article>');
    assert.equal(await readArticle(browser,page),null,'oversized DOM should fall back');
  }finally{await browser.close();}
  console.log('PASS Mozilla Readability extraction, metadata, visible text and fallback limits');
}
main().catch(error=>{console.error(error);process.exitCode=1;});
