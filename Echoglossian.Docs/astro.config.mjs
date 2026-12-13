import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

import {
  docsDescription,
  docsTitle,
  locales,
  siteBase,
  siteUrl,
  technicalSidebar,
  userSidebar,
} from './src/site-config.mjs';

export default defineConfig({
  site: siteUrl,
  base: siteBase,
  markdown: {
    syntaxHighlight: {
      type: 'shiki',
      excludeLangs: ['math', 'mermaid'],
    },
  },
  vite: {
    build: {
      chunkSizeWarningLimit: 700,
    },
  },
  integrations: [
    starlight({
      title: docsTitle,
      logo: { src: './src/assets/icon.png', alt: '' },
      favicon: '/favicon.png',
      components: {
        Footer: './src/components/SiteFooter.astro',
        Hero: './src/components/Landing.astro',
        PageTitle: './src/components/PageTitle.astro',
      },
      description: docsDescription,
      defaultLocale: 'root',
      locales,
      social: [
        {
          icon: 'github',
          label: 'GitHub',
          href: 'https://github.com/lokinmodar/Echoglossian',
        },
      ],
      sidebar: [
        {
          label: 'User guide',
          translations: {
            da: 'Brugervejledning',
            de: 'Benutzerhandbuch',
            el: 'Οδηγός χρήσης',
            es: 'Guía de usuario',
            eu: 'Erabiltzailearen gida',
            fr: 'Guide utilisateur',
            it: 'Guida utente',
            pt: 'Guia de utilização',
            'pt-BR': 'Guia do usuário',
            ru: 'Руководство пользователя',
          },
          items: userSidebar,
        },
        {
          label: 'Technical reference',
          translations: {
            da: 'Teknisk reference',
            de: 'Technische Referenz',
            el: 'Τεχνική τεκμηρίωση',
            es: 'Referencia técnica',
            eu: 'Erreferentzia teknikoa',
            fr: 'Référence technique',
            it: 'Riferimento tecnico',
            pt: 'Referência técnica',
            'pt-BR': 'Referência técnica',
            ru: 'Техническая документация',
          },
          items: technicalSidebar,
        },
      ],
      customCss: ['./src/styles/custom.css'],
    }),
  ],
});
