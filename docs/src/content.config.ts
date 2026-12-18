import { defineCollection } from 'astro:content';
import { glob } from 'astro/loaders';
import { z } from 'astro/zod';

const docs = defineCollection({
	loader: glob({ pattern: '**/*.{md,mdx}', base: './src/content/docs' }),
	schema: z.object({
		title: z.string(),
		description: z.string().optional(),
		// Set false to hide the "Edit this page" link
		editUrl: z.boolean().default(true),
	}),
});

export const collections = { docs };
