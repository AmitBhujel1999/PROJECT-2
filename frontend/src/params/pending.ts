import type { ParamMatcher } from '@sveltejs/kit';

/** An entry made on a phone (online copy) that the computer has not booked yet: "p-M1-Q-000001". */
export const match: ParamMatcher = (param) => param.startsWith('p-');
