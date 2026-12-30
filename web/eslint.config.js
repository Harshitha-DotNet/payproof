// @ts-check
const eslint = require('typescript-eslint');
const angular = require('angular-eslint');

module.exports = eslint.config(
  { files: ['**/*.ts'], extends: [...eslint.configs.recommended, ...angular.configs.tsRecommended], processor: angular.processInlineTemplates },
  { files: ['**/*.html'], extends: [...angular.configs.templateRecommended, ...angular.configs.templateAccessibility] },
);
