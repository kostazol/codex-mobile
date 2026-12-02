/** Parse complete SDK XML reports without DTDs or external entities.
 * Reports are small; retain structural elements, never regex-scan logged CDATA. */
export function xmlReport(text,expectedRoot) {
 text=text.replace(/^\uFEFF/,'');const stack=[],roots=[];let i=0;
 while(i<text.length) {
  if(text[i]!=='<'){const end=text.indexOf('<',i),chunk=text.slice(i,end<0?text.length:end);if(!stack.length&&chunk.trim())throw Error('Text outside XML root');i=end<0?text.length:end;continue;}
  if(text.startsWith('<!--',i)){const end=text.indexOf('-->',i+4);if(end<0)throw Error('Truncated XML comment');i=end+3;continue;}
  if(text.startsWith('<![CDATA[',i)){if(!stack.length)throw Error('CDATA outside root');const end=text.indexOf(']]>',i+9);if(end<0)throw Error('Truncated XML CDATA');i=end+3;continue;}
  if(text.startsWith('<?',i)){const end=text.indexOf('?>',i+2);if(end<0)throw Error('Truncated XML instruction');i=end+2;continue;}
  if(text.startsWith('<!',i))throw Error('Unsupported XML declaration');
  let end=i+1,quote=null;
  for(;end<text.length;end++){const c=text[end];if(quote){if(c===quote)quote=null;}else if(c==='"'||c==="'")quote=c;else if(c==='>')break;}
  if(end>=text.length)throw Error('Truncated XML tag');
  const tag=text.slice(i,end+1),m=/^<(\/?)([A-Za-z_][A-Za-z0-9_.:-]*)([\s\S]*?)(\/?)>$/.exec(tag);
  if(!m)throw Error('Malformed XML tag');const [,closing,name,attrs,self]=m;
  if(closing){if(self||attrs.trim()||stack.pop()?.name!==name)throw Error('Mismatched XML close');}
  else {
   const values=Object.create(null);let rest=attrs;
   while(rest.trim()){const a=/^\s+([A-Za-z_][A-Za-z0-9_.:-]*)\s*=\s*(?:"([^"<]*)"|'([^'<]*)')/.exec(rest);if(!a||values[a[1]]!==undefined)throw Error('Malformed XML attribute');values[a[1]]=a[2]??a[3];rest=rest.slice(a[0].length);}
   const node={name,attrs:values,children:[]};if(stack.length)stack.at(-1).children.push(node);else roots.push(node);if(!self)stack.push(node);
  }
  i=end+1;
 }
 if(stack.length||roots.length!==1||roots[0].name!==expectedRoot)throw Error('Incomplete XML root '+expectedRoot);
 return roots[0];
}
export function completeXml(text,expectedRoot){return xmlReport(text,expectedRoot).attrs;}
export function xmlValue(text){return text?.replace(/&(?:quot|apos|lt|gt|amp);/g,x=>({'&quot;':'"','&apos;':"'",'&lt;':'<','&gt;':'>','&amp;':'&'}[x]));}
