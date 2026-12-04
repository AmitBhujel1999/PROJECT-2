<script lang="ts" module>
	import { tv, type VariantProps } from 'tailwind-variants';

	export const buttonVariants = tv({
		base: 'inline-flex items-center justify-center gap-2 whitespace-nowrap rounded-lg text-sm font-medium transition-all active:scale-[0.98] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-1 disabled:pointer-events-none disabled:opacity-50 [&_svg]:size-4 [&_svg]:shrink-0 cursor-pointer select-none',
		variants: {
			variant: {
				default: 'bg-gradient-to-b from-primary to-[color-mix(in_oklch,var(--primary)_82%,black)] text-primary-foreground shadow-sm shadow-primary/30 hover:brightness-110',
				destructive: 'bg-gradient-to-b from-destructive to-[color-mix(in_oklch,var(--destructive)_82%,black)] text-destructive-foreground shadow-sm shadow-destructive/30 hover:brightness-110',
				outline: 'border border-input bg-background shadow-xs hover:border-primary/50 hover:bg-accent hover:text-accent-foreground',
				secondary: 'bg-secondary text-secondary-foreground hover:bg-secondary/80',
				ghost: 'hover:bg-accent hover:text-accent-foreground',
				link: 'text-primary underline-offset-4 hover:underline'
			},
			size: {
				default: 'h-9 px-4 py-2',
				sm: 'h-8 rounded-lg px-3 text-xs',
				lg: 'h-10 rounded-lg px-6',
				icon: 'h-9 w-9'
			}
		},
		defaultVariants: { variant: 'default', size: 'default' }
	});

	export type ButtonVariant = VariantProps<typeof buttonVariants>['variant'];
	export type ButtonSize = VariantProps<typeof buttonVariants>['size'];
</script>

<script lang="ts">
	import type { HTMLAnchorAttributes, HTMLButtonAttributes } from 'svelte/elements';
	import { cn } from '$lib/utils';
	import Spinner from './spinner.svelte';

	type Props = HTMLButtonAttributes &
		Pick<HTMLAnchorAttributes, 'href' | 'target' | 'download' | 'rel'> & {
			variant?: ButtonVariant;
			size?: ButtonSize;
			loading?: boolean;
		};

	let {
		variant = 'default',
		size = 'default',
		loading = false,
		href,
		target,
		download,
		rel,
		class: className,
		type = 'button',
		disabled,
		children,
		...rest
	}: Props = $props();
</script>

{#if href}
	<a
		{href}
		{target}
		{download}
		rel={target === '_blank' ? 'noopener noreferrer' : rel}
		class={cn(buttonVariants({ variant, size }), className)}
		{...rest as HTMLAnchorAttributes}
	>
		{@render children?.()}
	</a>
{:else}
	<button {type} class={cn(buttonVariants({ variant, size }), className)} disabled={disabled || loading} {...rest}>
		{#if loading}<Spinner />{/if}
		{@render children?.()}
	</button>
{/if}
