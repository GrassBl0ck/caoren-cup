import fs from 'node:fs';
import path from 'node:path';
import { v4 as uuidv4 } from 'uuid';
import { TaskTemplate } from './types';
import { getDefaultTaskTemplate, isTaskTemplate, readStoredTaskTemplate } from './task-system';
import { writePrivateFile } from './identity/private-store-files';

export interface TaskPresetRecord {
    id: string;
    name: string;
    taskTemplate: TaskTemplate;
    createdAt: number;
    updatedAt: number;
    system?: boolean;
}

const PRESET_PATH = path.resolve(__dirname, '..', 'runtime', 'undercover-task-presets.json');
const clone = <T>(value: T): T => JSON.parse(JSON.stringify(value));
const defaultRecord = (): TaskPresetRecord => ({ id: 'system-default', name: '系统默认', taskTemplate: getDefaultTaskTemplate(), createdAt: Date.now(), updatedAt: Date.now(), system: true });
const normalizeName = (name: unknown) => String(name ?? '').trim();
const validateName = (name: unknown, presets: TaskPresetRecord[], ignoreId?: string) => {
    const normalized = normalizeName(name);
    if (!normalized || normalized.length > 40) throw new Error('预设名称不能为空且不能超过 40 个字符。');
    if (presets.some(p => p.id !== ignoreId && p.name === normalized)) throw new Error('预设名称已存在。');
    return normalized;
};

export const getTaskPresetPath = () => PRESET_PATH;

export const saveTaskPresets = (presets: TaskPresetRecord[]): void => {
    try {
        writePrivateFile(fs, PRESET_PATH, JSON.stringify(presets, null, 2));
    } catch {
        throw new Error('任务预设未能写入，请稍后重试。');
    }
};

export const loadTaskPresets = (): TaskPresetRecord[] => {
    let raw: string;
    try {
        raw = fs.readFileSync(PRESET_PATH, 'utf8');
    } catch (error) {
        if ((error as NodeJS.ErrnoException).code !== 'ENOENT')
            throw new Error('任务预设读取失败，原文件已保留，请稍后重试。');
        const defaults = [defaultRecord()];
        saveTaskPresets(defaults);
        return defaults;
    }

    let parsed: unknown;
    try { parsed = JSON.parse(raw.replace(/^\uFEFF/, '')); }
    catch { parsed = null; }
    const rows = Array.isArray(parsed) ? parsed : [];
    const valid: TaskPresetRecord[] = [];
    const seen = new Set<string>();
    for (const entry of rows) {
        if (typeof entry?.id !== 'string' || !entry.id || seen.has(entry.id)
            || typeof entry.name !== 'string' || !entry.name.trim()) continue;
        const template = readStoredTaskTemplate(entry.taskTemplate);
        if (!template) continue;
        entry.taskTemplate = template;
        if (entry.id === 'system-default') entry.system = true;
        valid.push(entry);
        seen.add(entry.id);
    }
    if (valid.length === rows.length && seen.has('system-default')) return valid;
    if (!seen.has('system-default')) valid.unshift(defaultRecord());

    // Copy, don't move: a failed repair must leave the original at its usual path.
    try {
        fs.copyFileSync(PRESET_PATH, `${PRESET_PATH}.corrupt-${uuidv4()}.json`, fs.constants.COPYFILE_EXCL);
    } catch {
        throw new Error('任务预设结构异常且无法备份，原文件已保留，请检查存储后重试。');
    }
    saveTaskPresets(valid);
    console.warn('[TaskPresetStore] 预设异常，原件已备份，已恢复系统默认和可用预设。');
    return valid;
};

export const getTaskPreset = (id: string) => loadTaskPresets().find(p => p.id === id);

export const createTaskPreset = (name: string, taskTemplate: TaskTemplate): TaskPresetRecord => {
    if (!isTaskTemplate(taskTemplate)) throw new Error('任务模板结构不完整，请检查格子、连线和替换任务。');
    const presets = loadTaskPresets();
    const now = Date.now();
    const record = { id: uuidv4(), name: validateName(name, presets), taskTemplate: clone(taskTemplate), createdAt: now, updatedAt: now };
    saveTaskPresets([...presets, record]);
    return record;
};

export const renameTaskPreset = (id: string, name: string): TaskPresetRecord => {
    const presets = loadTaskPresets();
    const target = presets.find(p => p.id === id);
    if (!target) throw new Error('预设不存在。');
    if (target.system) throw new Error('系统默认预设不能重命名。');
    target.name = validateName(name, presets, id); target.updatedAt = Date.now(); saveTaskPresets(presets); return target;
};

export const deleteTaskPreset = (id: string): void => {
    const presets = loadTaskPresets();
    const target = presets.find(p => p.id === id);
    if (!target) throw new Error('预设不存在。');
    if (target.system) throw new Error('系统默认预设不能删除。');
    saveTaskPresets(presets.filter(p => p.id !== id));
};
