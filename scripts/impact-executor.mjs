import {handlerFile} from './impact-inputs.mjs';
/** Executes only the selected handler. Collection/admission is deliberately later. */
export async function executeImpactStage(root,plan,stage,directory,options={}){const handler=await import('../'+handlerFile(stage));return handler.run(root,plan,stage,directory,options);}
