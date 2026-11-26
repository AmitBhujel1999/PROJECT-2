/**
 * Safe arithmetic for the F10 calculator: numbers, + - * / %, brackets, x/× as multiply, ÷ as divide.
 * "%" after a number is percent (10% = 0.1; 200+10% = 220, 200-10% = 180 like a desk calculator).
 * Returns null when the expression is incomplete or invalid. Never uses eval.
 */
export function evaluate(expr: string): number | null {
	const src = expr.replace(/,/g, '').replace(/[x×]/gi, '*').replace(/÷/g, '/').replace(/\s+/g, '');
	if (!src) return null;
	let i = 0;
	const peek = () => src[i];

	function number(): number {
		const m = /^\d*\.?\d+(e[+-]?\d+)?|^\d+\./i.exec(src.slice(i));
		if (!m) throw new Error('number');
		i += m[0].length;
		return Number(m[0]);
	}
	function factor(): number {
		if (peek() === '-') {
			i++;
			return -factor();
		}
		if (peek() === '+') {
			i++;
			return factor();
		}
		let v: number;
		if (peek() === '(') {
			i++;
			v = sum();
			if (peek() !== ')') throw new Error(')');
			i++;
		} else v = number();
		return v;
	}
	/** A factor with an optional percent sign: returns the value and whether it was a percent. */
	function pct(): { v: number; p: boolean } {
		const v = factor();
		if (peek() === '%') {
			i++;
			return { v: v / 100, p: true };
		}
		return { v, p: false };
	}
	function product(): { v: number; p: boolean } {
		let left = pct();
		while (peek() === '*' || peek() === '/') {
			const op = src[i++];
			const right = pct();
			if (op === '/' && right.v === 0) throw new Error('divide by zero');
			left = { v: op === '*' ? left.v * right.v : left.v / right.v, p: false };
		}
		return left;
	}
	function sum(): number {
		let v = product().v;
		while (peek() === '+' || peek() === '-') {
			const op = src[i++];
			const right = product();
			// 200 + 10% adds 10% of 200.
			const amount = right.p ? v * right.v : right.v;
			v = op === '+' ? v + amount : v - amount;
		}
		return v;
	}

	try {
		const v = sum();
		if (i !== src.length || !Number.isFinite(v)) return null;
		return v;
	} catch {
		return null;
	}
}

/** Result as plain text for an input box: at most 6 decimals, no trailing zeros. */
export function formatResult(v: number): string {
	const r = Math.round(v * 1e6) / 1e6;
	return String(Object.is(r, -0) ? 0 : r);
}
