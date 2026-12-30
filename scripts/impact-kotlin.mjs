/** @param {string} text */
export function nativeClassesInSource(text) {
 const classes=[...text.matchAll(/^(?:internal\s+)?class\s+([A-Za-z0-9_]+)/gm)];
 return classes.map((item,index)=>({suite:item[1],text:text.slice(item.index,classes[index+1]?.index??text.length)})).map(item=>({...item,methods:[...item.text.matchAll(/@Test\b(?:\([^)]*\))?\s+(?:suspend\s+)?fun\s+([A-Za-z0-9_]+)\s*\(/g)].map(x=>x[1])}));
}
