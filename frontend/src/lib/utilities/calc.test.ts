import { describe, expect, it } from 'vitest';
import { evaluate, formatResult } from './calc';

describe('calculator', () => {
	it('does arithmetic with precedence and brackets', () => {
		expect(evaluate('2+3*4')).toBe(14);
		expect(evaluate('(2+3)*4')).toBe(20);
		expect(evaluate('10 x 5')).toBe(50);
		expect(evaluate('100÷4')).toBe(25);
		expect(evaluate('-5+2')).toBe(-3);
		expect(evaluate('1,250.50*2')).toBe(2501);
	});
	it('handles percent like a desk calculator', () => {
		expect(evaluate('200+10%')).toBeCloseTo(220);
		expect(evaluate('200-10%')).toBeCloseTo(180);
		expect(evaluate('200*13%')).toBeCloseTo(26);
		expect(evaluate('50%')).toBe(0.5);
	});
	it('rejects bad input', () => {
		expect(evaluate('')).toBeNull();
		expect(evaluate('2+')).toBeNull();
		expect(evaluate('5/0')).toBeNull();
		expect(evaluate('alert(1)')).toBeNull();
		expect(evaluate('(2+3')).toBeNull();
	});
	it('formats results', () => {
		expect(formatResult(0.1 + 0.2)).toBe('0.3');
		expect(formatResult(1130)).toBe('1130');
		expect(formatResult(10 / 3)).toBe('3.333333');
	});
});
