import {registerHooks} from "node:module";
export const root=new URL("../../clients/typescript/",import.meta.url);
const entry=new URL("src/index.ts",root).href;
export const hooks=registerHooks({resolve(name,context,next){
  if(name==="@identity-access/client" || (name==="../dist/index.js" && context.parentURL?.startsWith(root.href+"test/")))
    return {shortCircuit:true,url:entry};
  if(context.parentURL?.startsWith(root.href+"src/") && name.startsWith(".") && name.endsWith(".js"))
    return next(name.slice(0,-3)+".ts",context);
  return next(name,context);
}});
