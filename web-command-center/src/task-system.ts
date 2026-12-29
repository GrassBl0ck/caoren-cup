// task-system.ts
import { TaskTemplate, TaskCell, Player } from './types';

export const getDefaultTaskTemplate = (): TaskTemplate => {
    const template: TaskTemplate = {
        cells: {
            'A1': { levelLabel: '3', description: '', level: 3, type: 'custom', nType: 'none', nValue: 0 },
            'A2': { levelLabel: '1', description: '', level: 1, type: 'custom', nType: 'none', nValue: 0 },
            'A3': { levelLabel: '4', description: '', level: 4, type: 'custom', nType: 'none', nValue: 0 },
            'B1': { levelLabel: '2', description: '', level: 2, type: 'custom', nType: 'none', nValue: 0 },
            'B2': { levelLabel: '5', description: '', level: 5, type: 'custom', nType: 'none', nValue: 0 },
            'B3': { levelLabel: '2', description: '', level: 2, type: 'custom', nType: 'none', nValue: 0 },
            'C1': { levelLabel: '4', description: '', level: 4, type: 'custom', nType: 'none', nValue: 0 },
            'C2': { levelLabel: '1', description: '', level: 1, type: 'custom', nType: 'none', nValue: 0 },
            'C3': { levelLabel: '3', description: '', level: 3, type: 'custom', nType: 'none', nValue: 0 },
        },
        lines: [
            ['A1', 'A2', 'A3'], ['B1', 'B2', 'B3'], ['C1', 'C2', 'C3'],
            ['A1', 'B1', 'C1'], ['A2', 'B2', 'C2'], ['A3', 'B3', 'C3'],
            ['A1', 'B2', 'C3'], ['A3', 'B2', 'C1'],
        ],
        replacementTask: { level: 4, description: '' }
    };
    for (const cell of Object.values(template.cells)) cell.hint = '';
    template.replacementTask.hint = '';
    return template;
};

// A malformed line can otherwise erase the previous grid and fail only at scoring time.
export const isTaskTemplate = (input: unknown): input is TaskTemplate => {
    const record = (value: unknown) => !!value && typeof value === 'object' && !Array.isArray(value);
    if (!record(input)) return false;
    const { cells, lines, replacementTask } = input as TaskTemplate;
    return record(cells) && Object.keys(cells).length > 0 && Object.values(cells).every(record)
        && Array.isArray(lines) && lines.every(line => Array.isArray(line) && line.length > 0
            && line.every(id => typeof id === 'string' && Object.prototype.hasOwnProperty.call(cells, id)))
        && record(replacementTask);
};

// Only stored data may predate the replacement slot. Do not repair a new submission silently.
export const readStoredTaskTemplate = (input: unknown): TaskTemplate | undefined => {
    const candidate = input && typeof input === 'object' && 'cells' in input && !('replacementTask' in input)
        ? { ...input, replacementTask: getDefaultTaskTemplate().replacementTask }
        : input;
    return isTaskTemplate(candidate) ? candidate : undefined;
};

export const assignTaskGridToPlayer = (player: Player, template: TaskTemplate): void => {
    const grid: Record<string, TaskCell> = {};
    for (const [cellId, cell] of Object.entries(template.cells)) {
        grid[cellId] = {
            ...cell,
            cellId,
            currentCount: 0,
            status: 'Incomplete',
            isHintUsed: false,
            isReplaced: false,
            borderHistory: [],
        } as TaskCell;
    }
    player.taskGrid = grid;
};
