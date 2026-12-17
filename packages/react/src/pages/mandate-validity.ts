export type ValidityChoice = {validity:"permanent"} | {validity:"limited";expiresAt:string};

export function localMinute(d: Date) {
  const pad=(n:number)=>String(n).padStart(2,"0");
  return [d.getFullYear(),pad(d.getMonth()+1),pad(d.getDate())].join("-")+"T"+pad(d.getHours())+":"+pad(d.getMinutes());
}

// Use calendar months, clamping the day to the last day of the target month.
export function extendMonths(anchor:number, months:number) {
  if (!Number.isSafeInteger(months) || months < 1 || !Number.isFinite(anchor)) return "";
  const d = new Date(anchor);
  const day=d.getDate();
  d.setMonth(d.getMonth()+months,1);
  d.setDate(Math.min(day,new Date(d.getFullYear(),d.getMonth()+1,0).getDate()));
  if (d.getSeconds() || d.getMilliseconds()) d.setMinutes(d.getMinutes()+1,0,0);
  return !Number.isFinite(d.getTime()) || d.getFullYear()>9999 ? "" : localMinute(d);
}

export function exactExpiry(input:string, now:number) {
  if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(input)) return null;
  const d=new Date(input);
  if (!Number.isFinite(d.getTime()) || d.getTime()<=now || localMinute(d)!==input) return null;
  return d.toISOString();
}
