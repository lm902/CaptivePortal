import {readFileSync} from 'node:fs';
import {runInNewContext} from 'node:vm';
import assert from 'node:assert/strict';
const html=readFileSync(new URL('../Sample/index.html',import.meta.url),'utf8');
const code=html.match(/<script>([\s\S]+)<\/script>/)[1];
for (const status of [204,400,500,0]) {
  const button={},output={}, input={value:' 张三+ &😃 '};
  const form={querySelector:key=>key==='button'?button:input};
  let calls=0;
  const fetch=async(url,opts)=>{
    calls++;
    assert.equal(url,'/checkin?data='+encodeURIComponent(input.value.trim()));
    assert.equal(opts.cache,'no-store');
    if(!status) throw new Error('offline');
    return {status};
  };
  runInNewContext(code,{document:{querySelector:key=>key==='form'?form:output},fetch});
  const submit=()=>form.onsubmit({preventDefault(){}});
  await Promise.all([submit(),submit()]);
  assert.equal(calls,1);
  assert.equal(Boolean(form.hidden),status===204);
  assert.equal(button.disabled,status===204);
  assert.ok(output.textContent.includes(status===204?'成功':'未能确认'));
  console.log('PASS sample',status||'offline');
}
